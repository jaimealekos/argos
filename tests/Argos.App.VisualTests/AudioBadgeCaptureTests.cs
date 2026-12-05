using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Insignias reales de la plantilla de miniatura (tareas 123 y 124): una foto con nota y tres
/// audios y otra solo con audio, en claro y oscuro.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class AudioBadgeCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public AudioBadgeCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false, "oscuro")]
    [InlineData(true, "claro")]
    public async Task TemplateBadges_AreCapturedWithNoteAndWithAudioOnly(bool light, string theme)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/nota.jpg");
        tmp.WriteJpeg("A/solo-audio.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos().OrderBy(photo => photo.FileName).ToArray();
        catalog.SetPhotoNote(photos[0].Id, "una nota");
        catalog.AddRecording(photos[0].Id, "voz-1.wav", 1000);
        catalog.AddRecording(photos[0].Id, "voz-2.wav", 2000);
        catalog.AddRecording(photos[0].Id, "voz-3.wav", 3000);
        catalog.AddRecording(photos[1].Id, "voz.wav", 1000);

        var paths = new List<string>();
        try
        {
            _host.Run(() =>
            {
                var browser = new BrowserView(services);
                var window = new Window
                {
                    Content = browser,
                    Width = 900,
                    Height = 600,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                    Background = (Brush)_host.App.FindResource("Argos.Brush.Surface"),
                };
                if (light)
                {
                    window.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml",
                            UriKind.Absolute),
                    });
                }

                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                var viewModel = (BrowserViewModel)browser.DataContext;
                viewModel.Tree.Selected = viewModel.Tree.Root.Children
                    .First(node => node.Name.StartsWith("A", StringComparison.Ordinal));
                StaPump.PumpUntil(_host.Dispatcher,
                    () => viewModel.Grid.Cells.Count == 2 && viewModel.Grid.Cells.All(cell =>
                        cell.HasNote || cell.HasAudio), TimeSpan.FromSeconds(20));
                viewModel.Grid.ClearSelection();
                window.UpdateLayout();

                if (browser.Workspace.FindName("PhotoItems") is not ItemsControl items)
                    throw new InvalidOperationException("No se encontró la rejilla de miniaturas.");

                StaPump.PumpUntil(_host.Dispatcher, () =>
                    items.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first && first.ActualWidth > 0
                    && items.ItemContainerGenerator.ContainerFromIndex(1) is FrameworkElement second && second.ActualWidth > 0,
                    TimeSpan.FromSeconds(20));
                items.UpdateLayout();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                paths.Add(SaveWithBackground(items,
                    (Brush)_host.App.FindResource("Argos.Brush.Surface"),
                    $"t129-insignias-{theme}.png"));
                window.Close();
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }

        Assert.Single(paths);
        Assert.All(paths, path => Assert.True(new FileInfo(path).Length > 0));
    }

    private static string SaveWithBackground(FrameworkElement visual, Brush background, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);
        int width = Math.Max(1, (int)Math.Ceiling(visual.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(visual.ActualHeight));
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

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
            if (File.Exists(Path.Combine(directory.FullName, "Argos.sln")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("No se encontró Argos.sln ejecutando las pruebas dentro del repositorio.");
    }
}
