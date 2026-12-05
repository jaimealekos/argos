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

/// <summary>Vista previa entera con el reproductor de notas abierto, en claro y oscuro.</summary>
[Collection(VisualTestCollection.Name)]
public class AudioPreviewCaptureTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public AudioPreviewCaptureTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(false, "t129-vista-previa-audio-oscuro.png", 1)]
    [InlineData(true, "t129-vista-previa-audio-claro.png", 1)]
    [InlineData(false, "t139-vista-previa-30-notas.png", 30)]
    public async Task PreviewWithAudioStrip_IsCaptured(bool light, string fileName, int notes)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        string audioDir = services.Session.AudioDir;
        Directory.CreateDirectory(audioDir);
        WriteWav(Path.Combine(audioDir, "voz.wav"), seconds: 2);
        for (int index = 0; index < notes; index++)
            catalog.AddRecording(photoId, "voz.wav", 2000);
        double audioHeight = 0, previewHeight = 0;

        string path = string.Empty;
        try
        {
            _host.Run(() =>
            {
                var browser = new BrowserView(services);
                var window = new Window
                {
                    Content = browser,
                    Width = 1000,
                    Height = 700,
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
                StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count == 1, TimeSpan.FromSeconds(20));
                viewModel.Grid.SelectSingle(viewModel.Grid.Cells[0]);
                viewModel.PreviewOpen = true;
                viewModel.Workspace.ToggleAudio();
                StaPump.PumpUntil(_host.Dispatcher,
                    () => viewModel.Workspace.IsAudioVisible
                        && viewModel.Workspace.Audio.Peaks is not null
                        && viewModel.Preview.Tiles.Any(tile => tile.HasImage), TimeSpan.FromSeconds(20));
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                path = Save(browser, fileName);
                var strip = Descendants(browser).OfType<Argos.App.Audio.AudioStrip>().Single(item => item.Name == "PreviewAudio");
                audioHeight = strip.ActualHeight;
                previewHeight = ((FrameworkElement)VisualTreeHelper.GetParent(strip)).ActualHeight;
                window.Close();
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }

        Assert.True(new FileInfo(path).Length > 0);
        // Con muchas notas el reproductor no pasa de la mitad de la vista previa (tarea 139).
        Assert.True(audioHeight <= previewHeight / 2 + 1, $"Reproductor {audioHeight} de {previewHeight}.");
    }

    [Fact]
    public async Task FirstPhotoWithNotes_HidesThePlayer_UntilTheBadgeOpensItWithItsSplitter()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        string audioDir = services.Session.AudioDir;
        Directory.CreateDirectory(audioDir);
        WriteWav(Path.Combine(audioDir, "voz.wav"), seconds: 2);
        for (int index = 0; index < 3; index++)
            catalog.AddRecording(photoId, "voz.wav", 2000);
        bool stripBefore = true, splitterBefore = true, stripAfter = false, splitterAfter = false;
        double badgeHeight = 0;
        string path = string.Empty;

        try
        {
            _host.Run(() =>
            {
                var browser = new BrowserView(services);
                var window = new Window
                {
                    Content = browser,
                    Width = 1000,
                    Height = 700,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                    Background = (Brush)_host.App.FindResource("Argos.Brush.Surface"),
                };
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                var viewModel = (BrowserViewModel)browser.DataContext;
                viewModel.Tree.Selected = viewModel.Tree.Root.Children
                    .First(node => node.Name.StartsWith("A", StringComparison.Ordinal));
                StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count == 1, TimeSpan.FromSeconds(20));
                viewModel.PreviewOpen = true;
                viewModel.Grid.SelectSingle(viewModel.Grid.Cells[0]);
                StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Workspace.Audio.Notes.Count == 3, TimeSpan.FromSeconds(20));
                window.UpdateLayout();

                var strip = Descendants(browser).OfType<Argos.App.Audio.AudioStrip>().Single(item => item.Name == "PreviewAudio");
                DependencyObject previewGrid = VisualTreeHelper.GetParent(strip);
                var splitter = Descendants(previewGrid).OfType<GridSplitter>()
                    .Single(item => VisualTreeHelper.GetParent(item) == previewGrid);
                var badge = Descendants(browser).OfType<Button>().Single(item => item.Name == "AudioBadge");
                stripBefore = strip.IsVisible;
                splitterBefore = splitter.IsVisible;
                badgeHeight = badge.ActualHeight;
                path = Save(browser, "t144-vista-previa-notas-cerradas.png");

                badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                StaPump.PumpUntil(_host.Dispatcher, () => strip.IsVisible, TimeSpan.FromSeconds(20));
                stripAfter = strip.IsVisible;
                splitterAfter = splitter.IsVisible;
                window.Close();
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }

        Assert.True(new FileInfo(path).Length > 0);
        Assert.False(stripBefore, "El reproductor sale abierto sin pulsar el micrófono.");
        Assert.False(splitterBefore);
        Assert.Equal(56, badgeHeight);
        Assert.True(stripAfter);
        Assert.True(splitterAfter, "Abierto el reproductor, el divisor debe poder moverse.");
    }

    /// <summary>
    /// Tarea 154: fuera de Carpetas (Personas, Línea temporal, Mapa) la pestaña no reenviaba el
    /// audio y el reproductor salía siempre, vacío, y el micrófono no lo cerraba.
    /// </summary>
    [Fact]
    public async Task Timeline_PlayerFollowsTheBadge_LikeInFolders()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        string audioDir = services.Session.AudioDir;
        Directory.CreateDirectory(audioDir);
        WriteWav(Path.Combine(audioDir, "voz.wav"), seconds: 2);
        catalog.AddRecording(photoId, "voz.wav", 2000);
        catalog.AddRecording(photoId, "voz.wav", 2000);
        bool before = true, opened = false, closed = true;
        int notesShown = 0;

        try
        {
            _host.Run(() =>
            {
                var timeline = new Argos.App.Timeline.TimelineView(services);
                var window = new Window
                {
                    Content = timeline,
                    Width = 1000,
                    Height = 700,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                };
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                var timelineModel = (Argos.App.Timeline.TimelineViewModel)timeline.DataContext;
                var workspace = timelineModel.Workspace;
                // La foto de prueba no tiene fecha: se elige «Sin fecha».
                StaPump.PumpUntil(_host.Dispatcher, () => timelineModel.Undated == 1, TimeSpan.FromSeconds(20));
                _ = timelineModel.SelectUndatedAsync();
                StaPump.PumpUntil(_host.Dispatcher, () => workspace.Grid.Cells.Count == 1, TimeSpan.FromSeconds(20));
                workspace.PreviewOpen = true;
                workspace.Grid.SelectSingle(workspace.Grid.Cells[0]);
                StaPump.PumpUntil(_host.Dispatcher, () => workspace.Audio.Notes.Count == 2, TimeSpan.FromSeconds(20));
                window.UpdateLayout();

                var strip = Descendants(timeline).OfType<Argos.App.Audio.AudioStrip>().Single(item => item.Name == "PreviewAudio");
                var badge = Descendants(timeline).OfType<Button>().Single(item => item.Name == "AudioBadge");
                before = strip.IsVisible;

                badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                StaPump.PumpUntil(_host.Dispatcher, () => strip.IsVisible, TimeSpan.FromSeconds(20));
                opened = strip.IsVisible;
                notesShown = (strip.DataContext as Argos.App.Audio.AudioStripViewModel)?.Notes.Count ?? 0;

                badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                closed = strip.IsVisible;
                window.Close();
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }

        Assert.False(before, "El reproductor sale abierto sin pulsar el micrófono.");
        Assert.True(opened, "El micrófono no abre el reproductor.");
        Assert.Equal(2, notesShown);
        Assert.False(closed, "El micrófono no cierra el reproductor.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject nested in Descendants(child))
                yield return nested;
        }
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
            writer.Write((short)(Math.Sin(index * 2 * Math.PI * 220 / rate) * 12000));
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
