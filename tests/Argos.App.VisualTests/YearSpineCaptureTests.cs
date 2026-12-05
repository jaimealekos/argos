using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Capturas del lomo de año y del marbete de carpeta (tarea 34) para revisar el trabajo gráfico a
/// ojo: oscuro y claro, con S = 96 y S = 200, un lomo «Sin fecha» y una foto vertical con marbete.
/// No comprueba píxeles: deja los PNG en <c>tests/Argos.App.VisualTests/out</c> (no versionado).
/// </summary>
[Collection(VisualTestCollection.Name)]
public class YearSpineCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public YearSpineCaptureTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task GridWithSpinesAndFolderLabel_IsCapturedInBothThemesAndSizes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1989.08.11 Playa/vertical-1.jpg", width: 30, height: 60);
        tmp.WriteJpeg("1989.08.11 Playa/vertical-2.jpg", width: 30, height: 60);
        tmp.WriteJpeg("Caja 2/ROL-010/sin-fecha-1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        List<string> saved = new();
        _host.Run(() =>
        {
            var browser = new BrowserView(services) { Width = 1000, Height = 640 };
            var window = new Window
            {
                Content = browser,
                Width = 1000,
                Height = 640,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };

            ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
            try
            {
                window.Show();
                var viewModel = (BrowserViewModel)browser.DataContext;
                viewModel.Tree.Selected = viewModel.Tree.Root;
                StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));

                saved.AddRange(CaptureBoth(browser, viewModel, "dark"));
                _host.App.Resources.MergedDictionaries[0] = LightTheme();
                saved.AddRange(CaptureBoth(browser, viewModel, "light"));
            }
            finally
            {
                _host.App.Resources.MergedDictionaries[0] = dark;
                window.Close();
            }
        });

        services.CloseCollection();
        Assert.Equal(4, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    private List<string> CaptureBoth(BrowserView browser, BrowserViewModel viewModel, string theme)
    {
        var saved = new List<string>();
        foreach ((double cellSize, string label) in new[] { (96d, "96"), (200d, "200") })
        {
            viewModel.Grid.CellSize = cellSize;
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            saved.Add(Save(browser, $"spine-{theme}-{label}.png"));
        }

        return saved;
    }

    private static ResourceDictionary LightTheme() => new()
    {
        Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml", UriKind.Absolute),
    };

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    /// <summary>Sube desde la carpeta de salida de las pruebas hasta la raíz del repositorio.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Argos.App")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException(
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}; ejecuta las pruebas dentro del repositorio.");
    }
}
