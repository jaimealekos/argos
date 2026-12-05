using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Settings;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

#pragma warning disable WPF0001

namespace Argos.App.VisualTests;

/// <summary>Tarea 167: la sección «Transcripción de voz» descargando, en claro y en oscuro.</summary>
[Collection(VisualTestCollection.Name)]
public class Tarea167WhisperSettingsThemeTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea167WhisperSettingsThemeTests(VisualTestHost host) => _host = host;

    [Fact]
    public void WhisperSection_IsCapturedDownloadingInDarkAndLight()
    {
        var saved = new List<string>();
        _host.Run(() =>
        {
            WithTheme("Dark", ThemeMode.Dark, () => CaptureDownloading("t167-whisper-oscuro.png", saved));
            WithTheme("Light", ThemeMode.Light, () => CaptureDownloading("t167-whisper-claro.png", saved));
        });

        Assert.Equal(2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0, $"La captura {path} está vacía."));
    }

    private void CaptureDownloading(string fileName, List<string> saved)
    {
        using var tmp = new TempCollection();
        const long size = 100_000_000;
        var settings = new AppSettingsStore(tmp.SettingsPath);
        settings.Save(settings.Load() with
        {
            ModelsPath = tmp.Root,
            Transcriber = new TranscriberSettings
            {
                ModelUrl = "https://example.test/ggml-large-v3.bin",
                ModelSize = size,
                ModelSha256 = new string('0', 64),
            },
        });

        var handler = new SlowDownloadHandler(size, TimeSpan.FromMilliseconds(5));
        var services = new AppServices(settings, new FakeDialogService(), whisperHandler: handler);
        Task download = services.WhisperModel.DownloadAsync();
        SettingsDialog? dialog = null;
        try
        {
            var viewModel = new SettingsViewModel(services) { StartInTranscription = true };
            dialog = new SettingsDialog(viewModel)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -20_000,
                Top = -20_000,
            };
            if (dialog.Content is Panel panel)
                panel.Background = dialog.Background;
            dialog.Show();
            dialog.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            bool progress = StaPump.PumpUntil(_host.Dispatcher,
                () => viewModel.Whisper.IsProgressVisible && viewModel.Whisper.Progress > 0.01,
                TimeSpan.FromSeconds(10));
            Assert.True(progress, "La descarga no llegó a mostrar progreso.");

            dialog.UpdateLayout();
            var section = (FrameworkElement)dialog.FindName("TranscriptionSection");
            saved.Add(Save(section, fileName));
        }
        finally
        {
            services.WhisperModel.Cancel();
            download.Wait(TimeSpan.FromSeconds(10));
            dialog?.Close();
            services.DisposeWhisperModel();
        }
    }

    private void WithTheme(string palette, ThemeMode mode, Action action)
    {
        ThemeMode originalMode = _host.App.ThemeMode;
        ResourceDictionary original = _host.App.Resources.MergedDictionaries.First(IsColorsDictionary);
        try
        {
            ReplaceColors(new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/Argos;component/Theme/Colors.{palette}.xaml",
                    UriKind.Absolute),
            });
            _host.App.ThemeMode = mode;
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            action();
        }
        finally
        {
            ReplaceColors(original);
            _host.App.ThemeMode = originalMode;
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        }
    }

    private void ReplaceColors(ResourceDictionary colors)
    {
        var dictionaries = _host.App.Resources.MergedDictionaries;
        for (int index = dictionaries.Count - 1; index >= 0; index--)
        {
            if (IsColorsDictionary(dictionaries[index]))
                dictionaries.RemoveAt(index);
        }

        dictionaries.Insert(0, colors);
    }

    private static bool IsColorsDictionary(ResourceDictionary dictionary) =>
        dictionary.Source is { } source
        && source.OriginalString.Contains("/Theme/Colors.", StringComparison.Ordinal)
        && !source.OriginalString.Contains("Colors.Shared", StringComparison.Ordinal);

    /// <summary>
    /// Pinta el elemento con un VisualBrush sobre el fondo de la ventana: Render directo de un hijo
    /// de la ventana lo desplaza a su posición en ella y la captura sale vacía.
    /// </summary>
    private static RenderTargetBitmap Render(FrameworkElement visual)
    {
        double width = Math.Ceiling(visual.ActualWidth);
        double height = Math.Ceiling(visual.ActualHeight);
        Brush background = Window.GetWindow(visual)?.Background ?? Brushes.Transparent;
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        return bitmap;
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(visual)));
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

    private sealed class SlowDownloadHandler : HttpMessageHandler
    {
        private readonly long _size;
        private readonly TimeSpan _delay;

        public SlowDownloadHandler(long size, TimeSpan delay)
        {
            _size = size;
            _delay = delay;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new SlowZeroStream(_size, _delay));
            content.Headers.ContentLength = _size;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class SlowZeroStream : Stream
    {
        private const int Chunk = 64 * 1024;
        private readonly long _length;
        private readonly TimeSpan _delay;
        private long _position;

        public SlowZeroStream(long length, TimeSpan delay)
        {
            _length = length;
            _delay = delay;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_position >= _length)
                return 0;

            await Task.Delay(_delay, cancellationToken);

            int count = (int)Math.Min(buffer.Length, Math.Min(_length - _position, Chunk));
            buffer.Span[..count].Clear();
            _position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
