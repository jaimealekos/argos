using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>Capturas del reproductor de notas (tareas 123 y 124): una y varias, con texto.</summary>
[Collection(VisualTestCollection.Name)]
public class AudioStripCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public AudioStripCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AudioStrip_IsCapturedWithOneAndSeveralNotes(bool light, bool several)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        string path = string.Empty;

        try
        {
            _host.Run(() =>
            {
            var catalog = services.Session!.Db.Catalog;
            long photoId = catalog.GetPhotos().Single().Id;
            string audioDir = services.Session.AudioDir;
            Directory.CreateDirectory(audioDir);
            string file = Path.Combine(audioDir, "voz.wav");
            WriteWav(file, seconds: 2);
            long first = catalog.AddRecording(photoId, "voz.wav", 2000);
            catalog.SetTranscriptResult(first, TranscriptState.Done, "hola abuela",
                "modelo", new[] { new TranscriptSegment(0, 900, "hola"), new TranscriptSegment(900, 1900, "abuela") });
            if (several)
                catalog.AddRecording(photoId, "voz.wav", 5000);

            var playback = new AudioPlayback(services, new SilentBackend());
            var viewModel = new AudioStripViewModel(services, playback)
            {
                Dispatcher = null,
                PeaksLoader = note => Task.FromResult<WaveformPeaks?>(WaveformPeaks.Compute(note.AbsolutePath, CancellationToken.None)),
            };
            viewModel.OpenPhoto(photoId);
            if (several)
                viewModel.IsTranscriptOpen = true;

            var strip = new AudioStrip
            {
                DataContext = viewModel,
                Width = 760,
                Height = several ? 220 : 132,
            };
            var host = new Border
            {
                Padding = new Thickness(16),
                Background = (Brush)_host.App.FindResource("Argos.Brush.Surface"),
                Child = strip,
            };

            var window = new Window
            {
                Content = host,
                Width = 800,
                Height = several ? 260 : 172,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -20_000,
                Top = -20_000,
                Background = (Brush)_host.App.FindResource("Argos.Brush.Surface"),
            };
            if (light)
            {
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml", UriKind.Absolute),
                });
            }

            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            string name = $"t129-audio-{(several ? "varias" : "una")}-{(light ? "claro" : "oscuro")}.png";
            path = Save(host, name);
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
    public async Task PlayButton_ShowsPauseWhilePlaying_AndPlayAfterPausing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        string playing = string.Empty;
        string paused = string.Empty;

        try
        {
            _host.Run(() =>
            {
                var catalog = services.Session!.Db.Catalog;
                long photoId = catalog.GetPhotos().Single().Id;
                catalog.AddRecording(photoId, "voz.wav", 2000);
                var viewModel = new AudioStripViewModel(services, new AudioPlayback(services, new SilentBackend()))
                {
                    Dispatcher = null,
                    FileExists = _ => true,
                    PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null),
                };
                viewModel.OpenPhoto(photoId);
                var strip = new AudioStrip { DataContext = viewModel, Width = 600, Height = 132 };
                var window = new Window
                {
                    Content = strip,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                    SizeToContent = SizeToContent.WidthAndHeight,
                };
                window.Show();
                var glyph = (TextBlock)((Button)strip.FindName("PlayButton")).Content;

                viewModel.TogglePlayCommand.Execute(null);
                window.UpdateLayout();
                playing = glyph.Text;
                viewModel.TogglePlayCommand.Execute(null);
                window.UpdateLayout();
                paused = glyph.Text;
                window.Close();
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal("", playing);
        Assert.Equal("", paused);
    }

    private static void WriteWav(string path, int seconds)
    {
        const int rate = 8000;
        int samples = rate * seconds;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(samples * 2);
        for (int index = 0; index < samples; index++)
        {
            double value = Math.Sin(index * 2 * Math.PI * 220 / rate);
            writer.Write((short)(value * 12000));
        }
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

    private sealed class SilentBackend : IAudioPlaybackBackend
    {
        public event EventHandler? Ended { add { } remove { } }

        public bool IsPlaying => false;

        public TimeSpan Position => TimeSpan.Zero;

        public TimeSpan Duration => TimeSpan.Zero;

        public double SpeedRatio { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public void Open(string path, bool play)
        {
        }

        public void Play()
        {
        }

        public void Pause()
        {
        }

        public void Stop()
        {
        }

        public void Seek(TimeSpan position)
        {
        }

        public void Dispose()
        {
        }
    }
}
