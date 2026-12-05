using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Memory;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 120: el botón «Entrevista» en reposo y grabando (placa animada y barras), en tema claro
/// y oscuro, para revisarlo a ojo.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class InterviewBarCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public InterviewBarCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false, "t120-entrevista-reposo-oscuro.png")]
    [InlineData(true, "t120-entrevista-reposo-claro.png")]
    public void InterviewButton_IsCapturedInBothThemes(bool light, string fileName)
    {
        string path = string.Empty;
        _host.Run(() =>
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 8, 16, 8),
            };

            var rest = new InterviewButton();
            rest.ShowPreview(recording: false, Array.Empty<float>(), "0:00", silent: false);
            row.Children.Add(rest);

            var recording = new InterviewButton { Margin = new Thickness(16, 0, 0, 0) };
            recording.ShowPreview(recording: true, new[] { 0.2f, 0.6f, 0.9f, 0.55f, 0.25f }, "12:34", silent: false);
            row.Children.Add(recording);

            var host = new Grid
            {
                Width = 420,
                Height = 56,
                Background = (Brush)_host.App.FindResource("Argos.Brush.Window"),
            };
            host.Children.Add(row);

            var window = new Window
            {
                Content = host,
                Width = 420,
                Height = 56,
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
                    Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml",
                        UriKind.Absolute),
                });
            }

            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            path = Save(host, fileName);
            window.Close();
        });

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

        throw new DirectoryNotFoundException(
            $"No se encontró Argos.sln subiendo desde {AppContext.BaseDirectory}; ejecuta las pruebas dentro del repositorio.");
    }
}
