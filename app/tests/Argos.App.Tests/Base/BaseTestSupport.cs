using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.Core.Collections;

namespace Argos.App.Tests.Base;

/// <summary>Colección temporal con JPEG sintéticos para las pruebas de app-base.</summary>
internal sealed class TempCollection : IDisposable
{
    public string Root { get; }

    public string SettingsPath { get; }

    public string ArgosDir => Path.Combine(Root, "_argos");

    public TempCollection()
    {
        Root = Path.Combine(Path.GetTempPath(), "argos-app-base-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        SettingsPath = Path.Combine(Path.GetTempPath(), "argos-app-base-settings-" + Guid.NewGuid().ToString("N") + ".json");
    }

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public void WriteJpeg(string relative, int width = 40, int height = 30)
    {
        string full = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, SyntheticJpeg.Encode(width, height));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
        catch (UnauthorizedAccessException)
        {
            // Ídem.
        }

        try
        {
            if (File.Exists(SettingsPath))
                File.Delete(SettingsPath);
        }
        catch (IOException)
        {
            // Ídem.
        }
    }
}

/// <summary>Genera JPEG sintéticos sin depender de las utilidades de otros proyectos de prueba.</summary>
internal static class SyntheticJpeg
{
    public static byte[] Encode(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                byte value = (byte)(x * 255 / Math.Max(1, width - 1));
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();

        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>Servicio de diálogos falso, configurable, sin ventanas ni red.</summary>
internal sealed class FakeDialogService : IDialogService
{
    public string? FolderToReturn { get; set; }

    /// <summary>Respuesta al alta de colección: false (no es de negativos), true o null (cancelar).</summary>
    public bool? NegativesToReturn { get; set; } = false;

    public string? SaveFileToReturn { get; set; }

    public string? OpenFileToReturn { get; set; }

    public string? OpenFileInitialDirectory { get; private set; }

    public CoverCrop? CropToReturn { get; set; }

    public List<(string ImagePath, double Aspect, CoverCrop? Initial)> CropRequests { get; } = new();

    public bool ConfirmResult { get; set; } = true;

    /// <summary>Se ejecuta antes de registrar y responder la confirmación, para pruebas con espera.</summary>
    public Action? BeforeConfirm { get; set; }

    public string? PromptResult { get; set; }

    public List<(string Title, string Message)> Errors { get; } = new();

    public List<(string Title, string Message)> Infos { get; } = new();

    public List<string> Toasts { get; } = new();

    public List<(string Message, string? ActionText)> ToastDetails { get; } = new();

    public List<(string Title, string Message, string ConfirmText, string CancelText, bool Danger)> Confirms { get; } = new();

    public string? PickFolder(string title) => FolderToReturn;

    public string? PickSaveFile(string title, string filter, string defaultName) => SaveFileToReturn;

    public string? PickOpenFile(string title, string filter, string? initialDirectory = null)
    {
        OpenFileInitialDirectory = initialDirectory;
        return OpenFileToReturn;
    }

    public bool? AskNegativesCollection(string folderName) => NegativesToReturn;

    public CoverCrop? CropCover(string imagePath, double aspect, CoverCrop? initial = null,
        string? title = null, string? description = null)
    {
        CropRequests.Add((imagePath, aspect, initial));
        return CropToReturn;
    }

    public bool Confirm(string title, string message, string confirmText = "Aceptar", bool danger = false,
        string cancelText = "Cancelar")
    {
        BeforeConfirm?.Invoke();
        Confirms.Add((title, message, confirmText, cancelText, danger));
        return ConfirmResult;
    }

    public void ShowError(string title, string message) => Errors.Add((title, message));

    public void ShowInfo(string title, string message) => Infos.Add((title, message));

    public string? Prompt(string title, string label, string? initial = null, IReadOnlyList<string>? suggestions = null) =>
        PromptResult ?? initial;

    public void Toast(string message, string? actionText = null, Action? action = null)
    {
        Toasts.Add(message);
        ToastDetails.Add((message, actionText));
    }
}

/// <summary>Ejecuta trabajo en un hilo STA con Dispatcher propio, para probar miniaturas.</summary>
internal static class StaPump
{
    public static void Run(Action<Dispatcher> action, TimeSpan timeout)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(timeout))
            throw new TimeoutException("El hilo STA no terminó a tiempo.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public static bool PumpUntil(Dispatcher dispatcher, Func<bool> condition, TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25),
        };
        DateTime deadline = DateTime.UtcNow + timeout;
        timer.Tick += (_, _) =>
        {
            if (condition() || DateTime.UtcNow > deadline)
                frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        return condition();
    }
}
