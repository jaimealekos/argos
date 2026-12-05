using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Map;
using Argos.Core.Geo;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>
/// Tarea 75: cambio de nivel sin mezclar teselas, prioridad de peticiones, precarga de vecinos,
/// cancelación por niveles y presupuesto de memoria por bytes.
/// </summary>
public class MapTilePerformanceTests
{
    private static readonly TileSource Source = new(
        "prueba", "https://teselas.invalid/{z}/{x}/{y}.png", [], 19, "prueba");

    [Fact]
    public void ALevelChangePaintsTheNewLevelAtOnceAndOnlyAfterAllVisibleOrTheTimeout()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;

            // Primer nivel: se pinta y queda como nivel comprometido.
            control.Viewport.SetView(0, 0, 5);
            control.DrawTilesForTest();

            var exact = new List<(int Zoom, int X, int Y)>();
            control.ExactTileDrawnForTest = (zoom, x, y) => exact.Add((zoom, x, y));
            BitmapSource tile = CreateBitmap(1);
            control.SeedTileForTest(5, 16, 16, tile);
            control.SeedTileForTest(6, 32, 32, tile);
            control.SeedTileForTest(6, 33, 32, tile);

            // Nivel nuevo a medias: no se mezcla ninguna exacta suelta.
            control.Viewport.SetView(0, 0, 6);
            control.DrawTilesForTest();
            Assert.DoesNotContain(exact, item => item.Zoom == 6);

            // Pasado el plazo se pintan las que ya están, todas a la vez.
            now = now.AddMilliseconds(400);
            control.DrawTilesForTest();
            Assert.Contains(exact, item => item == (6, 32, 32));
            Assert.Contains(exact, item => item == (6, 33, 32));

            // Ya en el mismo nivel, una tesela que llega se pinta al llegar.
            exact.Clear();
            control.SeedTileForTest(6, 31, 32, tile);
            control.DrawTilesForTest();
            Assert.Contains(exact, item => item == (6, 31, 32));

            Unload(control);
        });
    }

    [Fact]
    public void AllVisibleTilesInMemoryCommitTheLevelBeforeTheDeadline()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;

            control.Viewport.SetView(0, 0, 5);
            control.DrawTilesForTest();

            BitmapSource tile = CreateBitmap(1);
            control.Viewport.SetView(0, 0, 6);
            foreach ((int x, int y) in control.VisibleTilesForTest(6))
            {
                control.SeedTileForTest(6, x, y, tile);
                // Un padre opaco debajo: la exacta solo se pinta si el nivel se confirma.
                control.SeedTileForTest(5, x >> 1, y >> 1, tile);
            }

            var exact = new List<(int Zoom, int X, int Y)>();
            control.ExactTileDrawnForTest = (zoom, x, y) => exact.Add((zoom, x, y));
            control.DrawTilesForTest();

            Assert.Contains(exact, item => item.Zoom == 6);
            Unload(control);
        });
    }

    [Fact]
    public void AnExactTileIsPaintedWhenTheNewLevelHasNothingBelow()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;

            control.Viewport.SetView(0, 0, 6);
            control.DrawTilesForTest();

            var exact = new List<(int Zoom, int X, int Y)>();
            control.ExactTileDrawnForTest = (zoom, x, y) => exact.Add((zoom, x, y));
            BitmapSource tile = CreateBitmap(1);
            control.SeedTileForTest(4, 8, 8, tile);

            // Alejar dos niveles: no hay padre ni hija de memoria que tapen el hueco.
            control.Viewport.SetView(0, 0, 4);
            control.DrawTilesForTest();

            Assert.Contains(exact, item => item == (4, 8, 8));
            Unload(control);
        });
    }

    [Fact]
    public void TheLevelSwapDeadlineCommitsEvenIfTheClockHasNotReachedIt()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;

            control.Viewport.SetView(0, 0, 5);
            control.DrawTilesForTest();

            BitmapSource tile = CreateBitmap(1);
            control.SeedTileForTest(5, 16, 16, tile);
            control.SeedTileForTest(6, 32, 32, tile);
            control.Viewport.SetView(0, 0, 6);
            var exact = new List<(int Zoom, int X, int Y)>();
            control.ExactTileDrawnForTest = (zoom, x, y) => exact.Add((zoom, x, y));
            control.DrawTilesForTest();
            Assert.DoesNotContain(exact, item => item.Zoom == 6);

            // El temporizador real puede saltar antes de que Clock() llegue al plazo.
            control.LevelSwapDeadlineForTest();
            control.DrawTilesForTest();

            Assert.Contains(exact, item => item == (6, 32, 32));
            Unload(control);
        });
    }

    [Fact]
    public void WheelZoomDoesNotCancelTheDestinationLevelRequests()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            control.Viewport.SetView(0, 0, 15);
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;
            var requested = new List<(int Zoom, int X, int Y)>();
            control.TileRequestedForTest = (zoom, x, y) => requested.Add((zoom, x, y));

            // Rueda de 15 a 17: las peticiones del destino salen antes de que llegue la animación.
            control.ZoomByWheelForTest(480, new Point(450, 300));
            (int zoom, int x, int y) = requested.First(item => item.Zoom == 17);

            // El primer fotograma sigue en el zoom 15 y limpia las peticiones que salen de vista.
            control.DrawTilesForTest();

            Assert.False(control.IsTileRequestCancelledForTest(zoom, x, y));
            Unload(control);
        });
    }

    [Fact]
    public void VisibleTilesAreRequestedFromTheCenterOutwards()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;
            var requested = new List<(int Zoom, int X, int Y)>();
            control.TileRequestedForTest = (zoom, x, y) => requested.Add((zoom, x, y));

            control.Viewport.SetView(0, 0, 6);
            control.DrawTilesForTest();

            Assert.True(requested.Count > 4);
            Assert.All(requested, item => Assert.Equal(6, item.Zoom));

            double previous = -1;
            foreach ((int _, int x, int y) in requested)
            {
                double distance = CenterDistanceSquared(x, y, 6);
                Assert.True(distance >= previous - 1e-12,
                    $"la petición ({x},{y}) no sigue el orden centro-fuera");
                previous = distance;
            }

            Unload(control);
        });
    }

    [Fact]
    public void TheWheelRequestsTheDestinationLevelBeforeTheAnimationArrives()
    {
        RunOnSta(() =>
        {
            MapControl control = new();
            control.Viewport.Resize(1920, 1080);
            control.Viewport.SetView(40, -3, 15);
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;
            var requested = new List<(int Zoom, int X, int Y)>();
            control.TileRequestedForTest = (zoom, x, y) => requested.Add((zoom, x, y));
            var anchor = new Point(1200, 400);

            control.ZoomByWheelForTest(480, anchor);

            Assert.NotEmpty(requested);
            Assert.All(requested, item => Assert.Equal(17, item.Zoom));

            var target = new MapViewport(1920, 1080);
            target.SetView(40, -3, 15);
            target.ZoomAt(17, anchor);
            (double lat, double lon) = target.CoordinateOf(anchor.X, anchor.Y);
            (double worldX, double worldY) = WebMercator.ToWorld(lat, lon);
            int count = 1 << 17;
            int expectedX = (int)Math.Floor(worldX * count);
            int expectedY = (int)Math.Floor(worldY * count);

            Assert.Contains(requested, item =>
                item.Zoom == 17 && item.X == expectedX && item.Y == expectedY);

            Unload(control);
        });
    }

    [Fact]
    public void AfterSettleNeighbourLevelsAndARingArePreloadedOnlyWhenNothingVisibleIsPending()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            var handler = new GatedTileHandler(gateZoom: 6);
            using var store = new TestStore(handler);
            control.Tiles = store.Store;
            var requested = new List<(int Zoom, int X, int Y)>();
            control.TileRequestedForTest = (zoom, x, y) => requested.Add((zoom, x, y));

            control.Viewport.SetView(0, 0, 6);
            control.DrawTilesForTest();
            control.SettleForTest();

            Assert.DoesNotContain(requested, item => item.Zoom is 5 or 7);

            // Un anillo de una tesela: alguna petición cae fuera de las teselas estrictamente visibles.
            int zoom = 5;
            int count = 1 << zoom;
            (double worldX, double worldY) = WebMercator.ToWorld(0, 0);
            double scale = control.Viewport.Scale;
            int firstX = (int)Math.Floor(worldX * count - (control.Viewport.Width / 2) / scale * count);
            int lastX = (int)Math.Floor(worldX * count + (control.Viewport.Width / 2) / scale * count);
            int firstY = (int)Math.Floor(worldY * count - (control.Viewport.Height / 2) / scale * count);
            int lastY = (int)Math.Floor(worldY * count + (control.Viewport.Height / 2) / scale * count);
            bool RingRequested((int Zoom, int X, int Y) item) => item.Zoom == zoom
                && (item.X < firstX || item.X > lastX || item.Y < firstY || item.Y > lastY);

            handler.Release();
            PumpUntil(() => requested.Any(item => item.Zoom == 7) && requested.Any(RingRequested),
                TimeSpan.FromSeconds(10));

            Assert.Contains(requested, item => item.Zoom == 5);
            Assert.Contains(requested, item => item.Zoom == 7);
            Assert.Contains(requested, RingRequested);

            Unload(control);
        });
    }

    [Fact]
    public void NeighbourPreloadFitsTheMemoryBudgetAndPrioritisesTheLevelAbove()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new ImmediateTileHandler());
            control.Tiles = store.Store;
            // Tres teselas al tamaño que usa el control: con pantalla al 150 % son de 512 px (tarea 149).
            control.TileMemoryBudgetForTest = 3 * control.EstimatedPreloadTileBytesForTest;
            var requested = new List<(int Zoom, int X, int Y)>();
            control.TileRequestedForTest = (zoom, x, y) => requested.Add((zoom, x, y));

            control.SettleForTest();
            PumpUntil(() => requested.Count >= 3, TimeSpan.FromSeconds(5));
            PumpFor(TimeSpan.FromMilliseconds(300));

            Assert.Equal(3, requested.Count);
            Assert.All(requested, item => Assert.Equal(7, item.Zoom));
            Unload(control);
        });
    }

    [Fact]
    public void RequestsOfTheAdjacentLevelsAreNotCancelledWhenTheyLeaveTheView()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;
            control.Viewport.SetView(0, 0, 6);

            control.RequestTileForTest(5, 0, 0);
            control.RequestTileForTest(6, 20, 20);
            control.RequestTileForTest(7, 100, 100);
            control.RequestTileForTest(8, 200, 200);

            control.DrawTilesForTest();

            Assert.False(control.IsTileRequestCancelledForTest(5, 0, 0));
            Assert.False(control.IsTileRequestCancelledForTest(7, 100, 100));
            Assert.True(control.IsTileRequestCancelledForTest(8, 200, 200));

            Unload(control);
        });
    }

    [Fact]
    public void RetainedOffscreenRequestsAreCappedAndTheOldestAreCancelled()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;
            control.Viewport.SetView(0, 0, 6);

            // 40 peticiones del nivel contiguo que ya no están a la vista.
            for (int index = 0; index < 40; index++)
            {
                now = now.AddMilliseconds(10);
                control.RequestTileForTest(7, 100 + index, 100);
            }

            control.DrawTilesForTest();

            int retained = 0;
            for (int index = 0; index < 40; index++)
            {
                if (!control.IsTileRequestCancelledForTest(7, 100 + index, 100))
                    retained++;
            }

            Assert.InRange(retained, 1, MapControl.MaxRetainedOffscreenRequestsForTest);
            Assert.True(control.IsTileRequestCancelledForTest(7, 100, 100));
            Assert.False(control.IsTileRequestCancelledForTest(7, 139, 100));

            Unload(control);
        });
    }

    [Fact]
    public void RecentFailedTilesAreRememberedButBounded()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new ImmediateFailureHandler());
            control.Tiles = store.Store;

            control.RequestTileForTest(8, 0, 0);
            PumpUntil(() => !control.IsTileRequestPendingForTest(8, 0, 0), TimeSpan.FromSeconds(2));
            Assert.True(control.TileEntryExistsForTest(8, 0, 0));

            // Muchos fallos más: se conservan como mucho los MaxRememberedTileFailures recientes.
            for (int index = 0; index < 300; index++)
                control.RequestTileForTest(8, index, 0);
            PumpUntil(() => control.PendingTileRequestCountForTest == 0, TimeSpan.FromSeconds(10));

            Assert.True(control.TileCountForTest <= MapControl.MaxRememberedTileFailuresForTest);
            Unload(control);
        });
    }

    [Fact]
    public void CancelledEntriesArePurged()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            using var store = new TestStore(new GatedTileHandler());
            control.Tiles = store.Store;

            control.RequestTileForTest(9, 0, 0);
            Assert.True(control.TileEntryExistsForTest(9, 0, 0));

            control.CancelTileRequestForTest(9, 0, 0);
            PumpUntil(() => !control.IsTileRequestPendingForTest(9, 0, 0), TimeSpan.FromSeconds(2));

            Assert.False(control.TileEntryExistsForTest(9, 0, 0));
            Unload(control);
        });
    }

    [Fact]
    public void TheMemoryBudgetEvictsTheLeastRecentlyUsedButNeverAVisibleTile()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.TileMemoryBudgetForTest = 3 * 16 * 16 * 4;
            control.SetVisibleTilesForTest((6, 0, 0));

            BitmapSource tile = CreateBitmap(16);
            control.SeedTileForTest(6, 0, 0, tile);
            now = now.AddSeconds(1);
            control.SeedTileForTest(6, 1, 0, tile);
            now = now.AddSeconds(1);
            control.SeedTileForTest(6, 2, 0, tile);
            now = now.AddSeconds(1);
            control.SeedTileForTest(6, 3, 0, tile);
            now = now.AddSeconds(1);
            control.SeedTileForTest(6, 4, 0, tile);

            Assert.True(control.HasTileForTest(6, 0, 0), "se desalojó una tesela visible");
            Assert.False(control.HasTileForTest(6, 1, 0));
            Assert.False(control.HasTileForTest(6, 2, 0));
            Assert.True(control.HasTileForTest(6, 3, 0));
            Assert.True(control.HasTileForTest(6, 4, 0));
            Assert.True(control.TileBytesForTest <= control.TileMemoryBudgetForTest);
        });
    }

    private static MapControl CreateControl()
    {
        var control = new MapControl();
        control.Viewport.Resize(900, 600);
        control.Viewport.SetView(0, 0, 6);
        return control;
    }

    private static double CenterDistanceSquared(int x, int y, int zoom)
    {
        int count = 1 << zoom;
        double dx = (x + 0.5) / count - 0.5;
        double dy = (y + 0.5) / count - 0.5;
        return dx * dx + dy * dy;
    }

    private static BitmapSource CreateBitmap(int side)
    {
        var pixels = new byte[side * side * 4];
        for (int index = 3; index < pixels.Length; index += 4)
            pixels[index] = 255;
        BitmapSource bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Unload(MapControl control) =>
        control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void PumpUntil(Func<bool> done, TimeSpan timeout)
    {
        DateTime limit = DateTime.UtcNow + timeout;
        while (!done() && DateTime.UtcNow < limit)
            PumpFrame();
    }

    private static void PumpFor(TimeSpan duration)
    {
        DateTime limit = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < limit)
            PumpFrame();
    }

    private static void PumpFrame()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Background,
            (sender, _) => { ((DispatcherTimer)sender!).Stop(); frame.Continue = false; },
            Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class TestStore : IDisposable
    {
        private readonly string _cache;

        public TestStore(HttpMessageHandler handler)
        {
            _cache = Path.Combine(Path.GetTempPath(), "argos-maptile-" + Guid.NewGuid().ToString("N"));
            Store = new TileStore(Source, _cache, 64L * 1024 * 1024, handler);
        }

        public TileStore Store { get; }

        public void Dispose()
        {
            Store.Dispose();
            try
            {
                if (Directory.Exists(_cache))
                    Directory.Delete(_cache, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // La caché del banco puede quedar si un fichero aún está abierto.
            }
        }
    }

    // Manejador que retiene las respuestas de un zoom hasta que la prueba las suelta; así se ve el
    // estado «petición pendiente» sin depender de la red.
    private sealed class GatedTileHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly int _gateZoom;

        public GatedTileHandler(int gateZoom = -1) => _gateZoom = gateZoom;

        public ConcurrentQueue<int> Requests { get; } = new();

        public void Release() => _gate.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            int zoom = ZoomOf(request.RequestUri!);
            Requests.Enqueue(zoom);
            if (zoom == _gateZoom || _gateZoom < 0)
                await _gate.Task.WaitAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(OnePixelPng) };
        }
    }

    private sealed class ImmediateTileHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(OnePixelPng),
        });
    }

    private sealed class ImmediateFailureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static int ZoomOf(Uri uri) =>
        int.Parse(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[0],
            CultureInfo.InvariantCulture);

    private static readonly byte[] OnePixelPng = CreatePng();

    private static byte[] CreatePng()
    {
        BitmapSource bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 0, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
