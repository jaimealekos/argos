using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Argos.App.Shell;
using Argos.App.Viewer;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Printing;

namespace Argos.App.Printing;

/// <summary>Punto de enganche de Preparar e imprimir y el registro de impresión.</summary>
public static class PrintModule
{
    /// <summary>
    /// Abre Preparar e imprimir para la foto actual: la del visor si está abierto o, si no, la del
    /// foco o la primera seleccionada de la pantalla activa.
    /// </summary>
    public static async Task OpenPrepareAsync(AppServices services, Window? owner)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));

        long? photoId = ResolvePhotoId(services);
        if (photoId is null || services.Session is null)
            return;

        Photo? photo = services.TryWithDatabase(session => session.Db.Catalog.GetPhoto(photoId.Value));
        if (photo is null || photo.Missing)
        {
            services.Dialogs.ShowError("No se pudo preparar la impresión",
                "La foto actual no está disponible. Comprueba que el disco está conectado.");
            return;
        }

        string absolute = RelPath.ToAbsolute(services.Session.RootPath, photo.RelPath);
        if (!File.Exists(absolute))
        {
            services.Dialogs.ShowError("No se pudo preparar la impresión",
                $"No se encuentra «{photo.RelPath}». Puede que se haya movido o que el disco no esté conectado.");
            return;
        }

        Mouse.OverrideCursor = Cursors.Wait;
        BitmapSource full;
        try
        {
            // Mismo cargador que el visor a resolución completa; la orientación EXIF y la rotación
            // de usuario ya quedan aplicadas en los píxeles, así que el marco parte de ahí.
            full = await Task.Run(() => ImageLoader.Load(absolute, 0, photo.UserRotation)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar la foto para imprimir: {ex.Message}");
            services.Dialogs.ShowError("No se pudo preparar la impresión",
                $"No se pudo cargar la foto: {ex.Message}. Las fotos no se han tocado.");
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        PrepareChoice? seed = null;
        while (true)
        {
            PrepareChoice? choice = PrepareWindow.Show(owner, full, full.PixelWidth, full.PixelHeight, seed);
            if (choice is null)
                return;

            PreparedPrint prepared;
            try
            {
                PrepareChoice chosen = choice;
                prepared = await Task.Run(() => PrintPrep.Prepare(full, Orient.Identity, chosen.Crop,
                    chosen.Size, chosen.Dpi, chosen.Angle)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No se pudo preparar el papel: {ex.Message}");
                services.Dialogs.ShowError("No se pudo preparar el papel",
                    $"El recorte o el remuestreo falló: {ex.Message}. Prueba con otro tamaño o encuadre.");
                return;
            }

            PrintOutcome outcome = PrintWindow.Show(owner, prepared,
                new PrintPhotoInfo(services.Session, photo.Id, photo.RelPath));
            if (!string.IsNullOrWhiteSpace(outcome.Message))
                services.Dialogs.Toast(outcome.Message.TrimStart(' ', '—'));
            if (!outcome.Back)
                return;

            seed = choice;
        }
    }

    /// <summary>
    /// Muestra un documento ya compuesto (p. ej. la hoja de contactos) con el mismo diálogo de
    /// impresora que las fotos y lo envía a la cola elegida.
    /// </summary>
    public static Task PrintDocumentAsync(
        AppServices services, FixedDocument document, string title, Window? owner)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(document);

        Window window = PrintWindows.MakeWindow(title, owner, resizable: true);
        window.Width = 980;
        window.Height = 780;

        var viewer = new DocumentViewer { Document = document };
        DockPanel root = PrintWindows.WithButtons(viewer, out Button print, out Button close);
        print.Content = "Imprimir…";
        close.Content = "Cerrar";
        print.Click += (_, _) =>
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
                return;

            try
            {
                dialog.PrintDocument(document.DocumentPaginator, title);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No se pudo imprimir «{title}»: {ex.Message}");
                services.Dialogs.ShowError("No se pudo imprimir",
                    $"{ex.Message} Comprueba que la impresora está encendida y disponible.");
            }
        };

        window.Content = root;
        window.ShowDialog();
        return Task.CompletedTask;
    }

    /// <summary>Abre el registro de impresión de esta colección o el general.</summary>
    public static void OpenLog(AppServices services, Window? owner)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));
        PrintLogWindow.Show(services, owner);
    }

    private static long? ResolvePhotoId(AppServices services)
    {
        ViewerWindow? viewer = Application.Current?.Windows.OfType<ViewerWindow>()
            .FirstOrDefault(window => window.IsVisible);
        if (viewer?.DataContext is ViewerViewModel viewModel && viewModel.PhotoId != 0)
            return viewModel.PhotoId;

        return services.CurrentPhotoProvider?.Invoke();
    }
}
