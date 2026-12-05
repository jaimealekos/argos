using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Map;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Geo;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 68: la pantalla Mapa con 500 puntos sintéticos y teselas falsas. Deja la captura en
/// <c>tests/Argos.App.VisualTests/out/tarea68-mapa.png</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class MapVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public MapVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task MapShowsFiveHundredPointsWithFakeTilesAndSavesTheCapture()
    {
        using var tmp = new TempCollection();
        for (int index = 0; index < 500; index++)
            tmp.WriteJpeg($"Mapa/{index:000}.jpg", 8, 8);

        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
            for (int index = 0; index < ids.Length; index++)
            {
                double lat = 40 + index % 100 * 0.01;
                double lon = -4 + index / 100 * 1.5;
                services.Session.Db.Catalog.SetLocation(ids[index], lat, lon);
            }

            byte[] tile = CreateTile();
            services.TileStoreFactory = source => new TileStore(
                source, Path.Combine(tmp.Root, "_tiles", source.Name), 64L * 1024 * 1024,
                new FakeTileHandler(tile));

            string capture = string.Empty;
            int markerCount = 0;

            _host.Run(() =>
            {
                var view = new MapView(services);
                var window = new Window
                {
                    Content = view,
                    Width = 1440,
                    Height = 900,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var viewModel = (MapViewModel)view.DataContext;
                    MapControl? map = Find<MapControl>(view);

                    StaPump.PumpUntil(_host.Dispatcher,
                        () => viewModel.Index is not null && map is { Markers.Count: > 0 },
                        TimeSpan.FromSeconds(30));
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                    Assert.NotNull(viewModel.Index);
                    Assert.Equal(500, viewModel.Index!.Count);
                    Assert.NotNull(map);
                    markerCount = map!.Markers.Count;
                    Assert.True(markerCount > 0, "el mapa no pintó ningún marcador");

                    capture = Save(view, "tarea68-mapa.png");
                }
                finally
                {
                    window.Close();
                }
            });

            Assert.True(File.Exists(capture), $"no se guardó la captura en {capture}");
            Assert.InRange(markerCount, 1, 300);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ChangingCollectionReassignsTheTileStores()
    {
        using var first = new TempCollection();
        using var second = new TempCollection();
        first.WriteJpeg("A/a.jpg");
        second.WriteJpeg("B/b.jpg");

        AppServices services = await BrowserTestSupport.OpenAsync(first);
        services.TileHttpHandler = new FakeTileHandler(CreateTile());
        services.Dispatcher = _host.Dispatcher;
        try
        {
            TileStore? initial = null;
            TileStore? after = null;
            _host.Run(() =>
            {
                var view = new MapView(services);
                var window = new Window
                {
                    Content = view,
                    Width = 800,
                    Height = 600,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    MapControl map = Find<MapControl>(view)
                        ?? throw new InvalidOperationException("La pantalla Mapa no tiene su control.");
                    initial = map.Tiles;

                    Task opening = Task.Run(() => services.OpenCollectionAsync(second.Root));
                    StaPump.PumpUntil(_host.Dispatcher,
                        () => opening.IsCompleted && !ReferenceEquals(map.Tiles, initial),
                        TimeSpan.FromSeconds(30));
                    opening.GetAwaiter().GetResult();
                    after = map.Tiles;
                }
                finally
                {
                    window.Close();
                }
            });

            Assert.NotNull(initial);
            Assert.NotNull(after);
            Assert.NotSame(initial, after);
            // El almacén viejo quedó liberado: una tesela que no esté en caché devuelve null.
            Assert.Null(await initial!.GetAsync(15, 1, 1, hiDpi: false, CancellationToken.None));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                return match;
            T? found = Find<T>(child);
            if (found is not null)
                return found;
        }

        return null;
    }

    private static byte[] CreateTile()
    {
        const int side = 256;
        byte[] pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                int offset = (y * side + x) * 4;
                bool grid = x % 32 == 0 || y % 32 == 0;
                pixels[offset] = grid ? (byte)0x3A : (byte)0x1C;
                pixels[offset + 1] = grid ? (byte)0x33 : (byte)0x17;
                pixels[offset + 2] = grid ? (byte)0x2A : (byte)0x10;
                pixels[offset + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96,
            PixelFormats.Pbgra32);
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
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null;
             directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Argos.App")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException(
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}.");
    }

    private sealed class FakeTileHandler : HttpMessageHandler
    {
        private readonly byte[] _png;

        public FakeTileHandler(byte[] png) => _png = png;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(_png),
        });
    }
}
