using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 163: capturas del monitor de la entrevista con una sesión sintética de 3 min (voz, silencio
/// y un tramo saturado) y del control completo con sus miniaturas, en tema claro y oscuro.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class InterviewMonitorCaptureTests
{
    private const long DurationMs = 180_000;

    private static readonly IReadOnlyList<InterviewPhotoEvent> Photos = new[]
    {
        new InterviewPhotoEvent(0, 1, "A/1.jpg"),
        new InterviewPhotoEvent(60_000, 2, "A/2.jpg"),
        new InterviewPhotoEvent(60_500, 3, "A/3.jpg"),   // tramo corto: línea discontinua
        new InterviewPhotoEvent(90_000, null, null),     // sin foto: rayado
    };

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public InterviewMonitorCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false, "t163-monitor-sesion-oscuro.png")]
    [InlineData(true, "t163-monitor-sesion-claro.png")]
    public void InterviewMonitor_WholeSession_ShowsWaveAndClipping(bool light, string fileName)
    {
        CaptureResult result = CaptureView(light, fileName, startMs: 0, spanMs: DurationMs);
        BitmapSource bitmap = Load(result.Path);

        Assert.True(new FileInfo(result.Path).Length > 0);
        Assert.True(HasColor(bitmap, result.Danger, x0: 375, x1: 401, y0: 28, y1: 80),
            "No se ve el rojo del tramo saturado.");
        Assert.True(HasColor(bitmap, result.Accent, x0: 100, x1: 250, y0: 28, y1: 80),
            "No se ven las barras ámbar de la voz.");
    }

    [Theory]
    [InlineData(false, "t163-monitor-acercado-oscuro.png")]
    [InlineData(true, "t163-monitor-acercado-claro.png")]
    public void InterviewMonitor_ZoomedToThirtySeconds_IsCaptured(bool light, string fileName)
    {
        CaptureResult result = CaptureView(light, fileName, startMs: 60_000, spanMs: 30_000);

        Assert.True(new FileInfo(result.Path).Length > 0);
    }

    [Theory]
    [InlineData(false, "t163-monitor-control-oscuro.png")]
    [InlineData(true, "t163-monitor-control-claro.png")]
    public async Task InterviewMonitorControl_IsCapturedWithHeaderAndThumbnails(bool light, string fileName)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        string path = string.Empty;

        try
        {
            var catalog = services.Session!.Db.Catalog;
            var photos = catalog.GetPhotos().OrderBy(photo => photo.RelPath).ToList();
            var events = new[]
            {
                new InterviewPhotoEvent(0, photos[0].Id, photos[0].RelPath),
                new InterviewPhotoEvent(30_000, photos[1].Id, photos[1].RelPath),
                new InterviewPhotoEvent(75_000, photos[2].Id, photos[2].RelPath),
            };

            _host.Run(() =>
            {
                var monitor = new InterviewMonitor { Loader = services.Thumbs };
                var host = new Grid
                {
                    Width = 900,
                    Height = 124,
                    Background = (Brush)_host.App.FindResource("Argos.Brush.Sunken"),
                };
                host.Children.Add(monitor);

                Window window = CreateWindow(host, light, 900, 124);
                window.Show();
                window.UpdateLayout();
                monitor.ShowPreview(BuildWaveform(180, addClipping: true), events, "3:00");
                window.UpdateLayout();
                PumpUntil(_host.Dispatcher, () => ThumbnailsLoaded(monitor, 3), TimeSpan.FromSeconds(4));
                window.UpdateLayout();

                path = Save(host, fileName);
                window.Close();
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.True(new FileInfo(path).Length > 0);
    }

    [Fact]
    public void InterviewMonitor_RendersTwoHoursInLessThanThirtyMilliseconds()
    {
        _host.Run(() =>
        {
            LiveWaveform waveform = BuildWaveform(7200, addClipping: false);
            var view = new InterviewMonitorView
            {
                Width = 900,
                Height = 96,
                Waveform = waveform,
                Photos = Photos,
                StartMs = 0,
                SpanMs = 7_200_000,
                DurationMs = 7_200_000,
            };
            view.Measure(new Size(900, 96));
            view.Arrange(new Rect(0, 0, 900, 96));
            view.UpdateLayout();

            var bitmap = new RenderTargetBitmap(900, 96, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view); // calentamiento

            var watch = Stopwatch.StartNew();
            for (int frame = 0; frame < 10; frame++)
            {
                view.InvalidateVisual();
                view.UpdateLayout();
                bitmap.Render(view);
            }

            watch.Stop();
            double average = watch.Elapsed.TotalMilliseconds / 10;
            Assert.True(average < 30, $"Fotograma medio {average:F1} ms (tope 30 ms)");
        });
    }

    private CaptureResult CaptureView(bool light, string fileName, long startMs, long spanMs)
    {
        string path = string.Empty;
        Color accent = default;
        Color danger = default;
        _host.Run(() =>
        {
            LiveWaveform waveform = BuildWaveform(180, addClipping: true);
            var view = new InterviewMonitorView
            {
                Width = 900,
                Height = 96,
                Waveform = waveform,
                Photos = Photos,
                StartMs = startMs,
                SpanMs = spanMs,
                DurationMs = DurationMs,
            };

            var host = new Grid
            {
                Width = 900,
                Height = 96,
                Background = (Brush)_host.App.FindResource("Argos.Brush.Sunken"),
            };
            host.Children.Add(view);

            Window window = CreateWindow(host, light, 900, 96);
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            accent = ColorOf(window, "Argos.Brush.Audio.Accent");
            danger = ColorOf(window, "Argos.Brush.Danger");
            path = Save(host, fileName);
            window.Close();
        });

        return new CaptureResult(path, accent, danger);
    }

    private Window CreateWindow(FrameworkElement content, bool light, double width, double height)
    {
        // WindowStyle.None todavía recorta el cromo: se da holgura para que el área útil quede entera.
        var window = new Window
        {
            Content = content,
            Width = width + 40,
            Height = height + 40,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -20_000,
            Top = -20_000,
            Background = (Brush)_host.App.FindResource("Argos.Brush.Sunken"),
        };
        if (light)
        {
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml",
                    UriKind.Absolute),
            });
        }

        return window;
    }

    private static Color ColorOf(FrameworkElement element, string key) =>
        ((SolidColorBrush)element.FindResource(key)).Color;

    private static LiveWaveform BuildWaveform(int seconds, bool addClipping)
    {
        const int rate = 1000;
        const double twoPi = 2 * Math.PI;
        int total = seconds * rate;
        var bytes = new byte[total * 2];
        var random = new Random(163);
        int index = 0;

        while (index < total)
        {
            int words = random.Next(3, 8);
            for (int word = 0; word < words && index < total; word++)
            {
                int syllables = random.Next(1, 4);
                for (int syllable = 0; syllable < syllables && index < total; syllable++)
                {
                    int duration = random.Next(80, 251);
                    double amplitude = 0.02 + random.NextDouble() * 0.58;
                    double frequency = random.Next(90, 260);
                    int length = Math.Min(duration, total - index);
                    for (int sample = 0; sample < length; sample++)
                    {
                        double envelope = Math.Sin(Math.PI * sample / duration);
                        double value = amplitude * envelope * Math.Sin(twoPi * frequency * sample / rate);
                        WriteSample(bytes, index, value);
                        index++;
                    }

                    index = Math.Min(total, index + random.Next(100, 601));
                }
            }

            index = Math.Min(total, index + random.Next(1000, 3001));
        }

        if (addClipping && total >= 80 * rate)
        {
            for (int sample = 75 * rate; sample < 80 * rate; sample++)
                WriteShort(bytes, sample, sample % 2 == 0 ? short.MaxValue : short.MinValue);
        }

        var waveform = new LiveWaveform(rate, 1);
        waveform.AppendPcm16(bytes);
        return waveform;
    }

    private static void WriteSample(byte[] bytes, int index, double value)
    {
        short sample = (short)Math.Clamp(value * 32767, short.MinValue, short.MaxValue);
        WriteShort(bytes, index, sample);
    }

    private static void WriteShort(byte[] bytes, int index, short sample)
    {
        bytes[index * 2] = (byte)(sample & 0xFF);
        bytes[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
    }

    private static bool ThumbnailsLoaded(InterviewMonitor monitor, int expected)
    {
        if (monitor.FindName("ThumbCanvas") is not Canvas canvas || canvas.Children.Count < expected)
            return false;

        foreach (UIElement child in canvas.Children)
        {
            if (child is Border { Child: AsyncImage { Source: null } })
                return false;
        }

        return true;
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> condition, TimeSpan timeout)
    {
        if (condition())
            return;

        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow + timeout;
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        timer.Tick += (_, _) =>
        {
            if (condition() || DateTime.UtcNow >= deadline)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static BitmapSource Load(string path)
    {
        var decoder = new PngBitmapDecoder(new Uri(path), BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return decoder.Frames[0];
    }

    private static bool HasColor(BitmapSource bitmap, Color color, int x0, int x1, int y0, int y1)
    {
        int stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);

        x0 = Math.Max(0, x0);
        y0 = Math.Max(0, y0);
        x1 = Math.Min(bitmap.PixelWidth, x1);
        y1 = Math.Min(bitmap.PixelHeight, y1);
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int offset = y * stride + x * 4;
                if (Math.Abs(pixels[offset] - color.B) <= 12
                    && Math.Abs(pixels[offset + 1] - color.G) <= 12
                    && Math.Abs(pixels[offset + 2] - color.R) <= 12)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);
        // Render(visual) aplica el desplazamiento del elemento dentro de la ventana y la captura sale
        // corrida; pintado con un VisualBrush queda el elemento solo, desde su esquina.
        int width = (int)Math.Ceiling(visual.ActualWidth);
        int height = (int)Math.Ceiling(visual.ActualHeight);
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
            context.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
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

    private sealed record CaptureResult(string Path, Color Accent, Color Danger);
}
