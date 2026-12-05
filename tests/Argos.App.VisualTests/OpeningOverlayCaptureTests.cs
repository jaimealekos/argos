using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>Captura de la pantalla de carga al abrir una colección (tarea 145), en tema claro y oscuro.</summary>
[Collection(VisualTestCollection.Name)]
public class OpeningOverlayCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public OpeningOverlayCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpeningOverlay_ShowsBarPercentAndSteps(bool light)
    {
        string file = Path.Combine(Path.GetTempPath(), $"argos-opening-{Guid.NewGuid():N}.json");
        string path = string.Empty;
        try
        {
            _host.Run(() =>
            {
                TimeSpan now = TimeSpan.Zero;
                var progress = new OpeningProgress(new OpeningTimes(file), () => now, _ => { });
                progress.Begin(@"C:\fotos\pelicula", "Película", closesPrevious: true);
                progress.Enter(OpeningStep.Closing);
                now += TimeSpan.FromMilliseconds(300);
                progress.Enter(OpeningStep.Database);
                now += TimeSpan.FromSeconds(3);
                progress.Tick();

                var overlay = new OpeningOverlay { DataContext = progress };
                var window = new Window
                {
                    Content = overlay,
                    Width = 1100,
                    Height = 720,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                    Background = (Brush)_host.App.FindResource("Argos.Brush.Window"),
                };
                if (light)
                {
                    window.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml", UriKind.Absolute),
                    });
                }

                window.Show();
                overlay.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                Assert.Equal(Visibility.Visible, overlay.Visibility);
                Assert.InRange(progress.Percent, 1, 99);
                path = Save(overlay, $"t145-carga-{(light ? "claro" : "oscuro")}.png");
                window.Close();
            });
        }
        finally
        {
            if (File.Exists(file))
                File.Delete(file);
        }

        Assert.True(new FileInfo(path).Length > 0);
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

        throw new DirectoryNotFoundException("No encuentro Argos.sln por encima de " + AppContext.BaseDirectory);
    }
}
