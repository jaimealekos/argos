using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Home;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Capturas del diálogo de encuadre de portada y de una tarjeta con portada propia (tarea 80), y del
/// mismo diálogo con la proporción del retrato de persona (tarea 101), para revisar el trabajo
/// gráfico a ojo. Deja los PNG en <c>tests/Argos.App.VisualTests/out</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class HomeCoverCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public HomeCoverCaptureTests(VisualTestHost host) => _host = host;

    [Fact]
    public void CoverCropDialogAndCardWithCustomCover_AreCapturedInBothThemes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/foto.jpg", width: 800, height: 600);
        string photo = tmp.PathOf("Buena/foto.jpg");

        var saved = new List<string>();
        _host.Run(() =>
        {
            ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
            try
            {
                saved.AddRange(CaptureBoth(photo, tmp.Root, "dark"));

                _host.App.Resources.MergedDictionaries[0] = LightTheme();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                saved.AddRange(CaptureBoth(photo, tmp.Root, "light"));
            }
            finally
            {
                _host.App.Resources.MergedDictionaries[0] = dark;
            }
        });

        Assert.Equal(4, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    [Fact]
    public void PortraitCropDialog_IsCapturedInDark()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Retrato/foto.jpg", width: 800, height: 600);
        string photo = tmp.PathOf("Retrato/foto.jpg");
        string? saved = null;

        _host.Run(() =>
        {
            var dialog = new CoverCropWindow(photo, 144.0 / 192.0, null,
                "Encuadrar el retrato",
                "Arrastra la foto y usa la rueda o la barra para elegir qué parte se verá en la ficha.")
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -20_000,
                Top = -20_000,
            };
            dialog.Show();
            dialog.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            saved = Save((FrameworkElement)dialog.Content, "tarea101-encuadre-dark.png");
            dialog.Close();
        });

        Assert.NotNull(saved);
        Assert.True(new FileInfo(saved!).Length > 0);
    }

    private List<string> CaptureBoth(string photo, string collectionRoot, string theme)
    {
        var saved = new List<string>();

        var cropDialog = new CoverCropWindow(photo, 1.6, null)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Left = -20_000,
            Top = -20_000,
        };
        cropDialog.Show();
        cropDialog.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        saved.Add(Save((FrameworkElement)cropDialog.Content, $"cover-dialog-{theme}.png"));
        cropDialog.Close();

        saved.Add(CaptureCard(collectionRoot, $"cover-card-{theme}.png"));
        return saved;
    }

    /// <summary>Tarjeta de Inicio con portada propia, usando la plantilla y el estilo reales.</summary>
    private string CaptureCard(string collectionRoot, string fileName)
    {
        var view = new HomeView();
        var card = new CollectionCard(
            collectionRoot,
            "Buena",
            3,
            new[] { Decode(SyntheticJpeg.Encode(60, 40)) },
            Available: true,
            LastOpenedText: null,
            CustomCover: Decode(SyntheticJpeg.Encode(320, 200)));

        var button = new Button
        {
            Content = card,
            ContentTemplate = (DataTemplate)view.FindResource("Argos.Home.CardContent"),
            Style = (Style)view.FindResource("Argos.Home.CardButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24),
        };

        var host = new Grid
        {
            Width = 400,
            Height = 360,
            Background = (Brush)view.FindResource("Argos.Brush.Window"),
        };
        host.Children.Add(button);

        var window = new Window
        {
            Content = host,
            Width = 400,
            Height = 360,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            Left = -20_000,
            Top = -20_000,
        };
        window.Show();
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        string path = Save(host, fileName);
        window.Close();
        return path;
    }

    private static BitmapSource Decode(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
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
