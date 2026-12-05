using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.App.Map;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Collections;
using Argos.Core.Geo;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>Caché por colección y progreso de la precarga de teselas (tarea 98).</summary>
public class MapTileCacheTests
{
    [Fact]
    public async Task WritableCollectionWritesTilesInsideItsOwnArgosFolder()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            LocalTileCacheRoot = local.Root,
            TileHttpHandler = new PngHandler(),
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            var store = services.GetTileStore(TileSource.Dark);

            Assert.NotNull(await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));

            Assert.True(File.Exists(Path.Combine(tmp.ArgosDir, "tiles", "esri-dark", "1", "0", "0.tile")));
            Assert.False(File.Exists(Path.Combine(local.Root, "esri-dark", "1", "0", "0.tile")));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ReadOnlyCollectionReadsItsTilesButLeavesNewOnesInTheLocalCache()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        CreatePortableTile(tmp, 3, 2, 3);

        var writable = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await writable.OpenCollectionAsync(tmp.Root);
        writable.CloseCollection();
        Directory.CreateDirectory(tmp.ArgosDir);
        var holder = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(holder));

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            LocalTileCacheRoot = local.Root,
            TileHttpHandler = new PngHandler(),
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            Assert.True(services.Session!.ReadOnly);
            var store = services.GetTileStore(TileSource.Dark);

            Assert.True(store.TryGetCached(3, 2, 3, hiDpi: false, out byte[]? portable));
            Assert.Equal(0x33, portable![8]);

            Assert.NotNull(await store.GetAsync(4, 1, 1, hiDpi: false, CancellationToken.None));
            Assert.True(File.Exists(Path.Combine(local.Root, "esri-dark", "4", "1", "1.tile")));
            Assert.False(File.Exists(Path.Combine(tmp.ArgosDir, "tiles", "esri-dark", "4", "1", "1.tile")));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task MapShowsDiscreetPrefetchProgressAndHidesItWhenDone()
    {
        using var tmp = new TempCollection();
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            services.SetMapPrefetchForTest(new MapPrefetchState(true, 12_345, 40_000));
            var viewModel = new MapViewModel(services);

            Assert.True(viewModel.ShowMapPrefetch);
            Assert.Equal("Preparando mapa sin conexión: 12.345 de 40.000", viewModel.MapPrefetchStatusText);
            Assert.InRange(viewModel.MapPrefetchProgress, 0.3, 0.31);

            services.SetMapPrefetchForTest(new MapPrefetchState(false, 40_000, 40_000));

            Assert.False(viewModel.ShowMapPrefetch);
            Assert.Null(viewModel.MapPrefetchStatusText);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task UnexpectedPrefetchErrorClearsTheProgressBar()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            Dispatcher = null,
            LocalTileCacheRoot = local.Root,
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            await services.TilePrefetchTask;
            UseSmallPrefetch(services);
            long photoId = services.Session!.Db.Catalog.GetPhotos().First().Id;
            services.Session.Db.Catalog.SetLocation(photoId, 40.0, -3.0);

            services.SetMapPrefetchForTest(new MapPrefetchState(true, 1, 10));
            services.TileStoreFactory = _ => throw new InvalidOperationException("almacén roto");
            services.RequestTilePrefetch();
            await services.TilePrefetchTask;

            Assert.Null(services.MapPrefetch);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task RequestWhileRunningRepeatsThePassAtTheEnd()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            Dispatcher = null,
            LocalTileCacheRoot = local.Root,
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            await services.TilePrefetchTask;
            UseSmallPrefetch(services);
            long photoId = services.Session!.Db.Catalog.GetPhotos().First().Id;
            services.Session.Db.Catalog.SetLocation(photoId, 40.0, -3.0);

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            services.TileHttpHandler = new GateHandler(gate.Task, () => started.TrySetResult());
            services.RequestTilePrefetch();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            services.RequestTilePrefetch();
            Assert.True(services.TilePrefetchRepeatPending);

            gate.SetResult();
            await services.TilePrefetchTask;

            Assert.True(services.TilePrefetchPassCount >= 2);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task LateProgressAfterCancellationIsIgnored()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            services.PublishMapPrefetchForTest(cts.Token, new MapPrefetchState(true, 5, 10));

            Assert.Null(services.MapPrefetch);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ClosingTheCollectionWaitsForThePrefetchTask()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            Dispatcher = null,
            LocalTileCacheRoot = local.Root,
        };
        await services.OpenCollectionAsync(tmp.Root);
        await services.TilePrefetchTask.WaitAsync(TimeSpan.FromSeconds(10));
        UseSmallPrefetch(services);
        long photoId = services.Session!.Db.Catalog.GetPhotos().First().Id;
        services.Session.Db.Catalog.SetLocation(photoId, 40.0, -3.0);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.TileHttpHandler = new BlockingHandler(started);
        services.RequestTilePrefetch();
        Assert.True(started.Task.Wait(TimeSpan.FromSeconds(10)),
            $"La precarga no pidió ninguna tesela (pasadas: {services.TilePrefetchPassCount}).");

        await services.CloseCollectionAsync();

        Assert.True(services.TilePrefetchTask.IsCompleted);
    }

    [Fact]
    public async Task PrefetchUsesTheCapturedSessionInsteadOfTheOpenOne()
    {
        using var first = new TempCollection();
        using var second = new TempCollection();
        using var local = new TempLocal();
        first.WriteJpeg("A/a.jpg");
        second.WriteJpeg("B/b.jpg");
        var services = new AppServices(new AppSettingsStore(first.SettingsPath), new FakeDialogService())
        {
            LocalTileCacheRoot = local.Root,
            TileHttpHandler = new PngHandler(),
        };
        await services.OpenCollectionAsync(first.Root);
        CollectionSession captured = services.Session!;
        services.CloseCollection();
        await services.OpenCollectionAsync(second.Root);
        try
        {
            using TileStore store = services.GetTileStore(TileSource.Dark, captured);
            Assert.NotNull(await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));

            Assert.True(File.Exists(Path.Combine(first.ArgosDir, "tiles", "esri-dark", "1", "0", "0.tile")));
            Assert.False(File.Exists(Path.Combine(second.ArgosDir, "tiles", "esri-dark", "1", "0", "0.tile")));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task StoresReleasedOnCollectionCloseDoNotThrowForTheMap()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            LocalTileCacheRoot = local.Root,
            TileHttpHandler = new PngHandler(),
        };
        await services.OpenCollectionAsync(tmp.Root);
        TileStore store = services.GetTileStore(TileSource.Dark);
        services.CloseCollection();

        Assert.Null(await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));
    }

    [Fact]
    public async Task MapShowsAWriteFailureInsteadOfFinishing()
    {
        using var tmp = new TempCollection();
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            var viewModel = new MapViewModel(services);

            services.SetMapPrefetchForTest(new MapPrefetchState(false, 3, 10, "disco lleno"));

            Assert.True(viewModel.ShowMapPrefetch);
            Assert.Equal("No se pudo guardar el mapa sin conexión: disco lleno", viewModel.MapPrefetchStatusText);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task WriteFailureDuringPrefetchIsPublishedAsError()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            Dispatcher = null,
            LocalTileCacheRoot = local.Root,
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            await services.TilePrefetchTask;
            UseSmallPrefetch(services);
            long photoId = services.Session!.Db.Catalog.GetPhotos().First().Id;
            services.Session.Db.Catalog.SetLocation(photoId, 40.0, -3.0);
            // Un fichero donde debería ir la carpeta de caché hace fallar todas las escrituras.
            string badRoot = Path.Combine(local.Root, "no-es-carpeta");
            File.WriteAllText(badRoot, "x");
            services.TileStoreFactory = source => new TileStore(source, badRoot, long.MaxValue, new PngHandler());

            services.RequestTilePrefetch();
            await services.TilePrefetchTask;

            Assert.NotNull(services.MapPrefetch);
            Assert.False(services.MapPrefetch!.Running);
            Assert.False(string.IsNullOrWhiteSpace(services.MapPrefetch.Error));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task RequestWhenThePassFinishesStartsANewPass()
    {
        using var tmp = new TempCollection();
        using var local = new TempLocal();
        tmp.WriteJpeg("A/a.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            Dispatcher = null,
            LocalTileCacheRoot = local.Root,
            TileHttpHandler = new PngHandler(),
        };
        await services.OpenCollectionAsync(tmp.Root);
        try
        {
            await services.TilePrefetchTask;
            UseSmallPrefetch(services);
            long photoId = services.Session!.Db.Catalog.GetPhotos().First().Id;
            services.Session.Db.Catalog.SetLocation(photoId, 40.0, -3.0);

            int finished = 0;
            services.TilePrefetchFinishedForTest = () =>
            {
                if (Interlocked.Increment(ref finished) == 1)
                    services.RequestTilePrefetch();
            };

            services.RequestTilePrefetch();
            await services.TilePrefetchTask.WaitAsync(TimeSpan.FromSeconds(10));
            for (int tries = 0; tries < 100 && services.TilePrefetchPassCount < 2; tries++)
                await Task.Delay(20);

            Assert.True(services.TilePrefetchPassCount >= 2,
                $"La petición llegó al terminar la pasada y se perdió (pasadas: {services.TilePrefetchPassCount}, ganchos: {finished}).");
        }
        finally
        {
            services.TilePrefetchFinishedForTest = null;
            services.CloseCollection();
        }
    }

    // Una sola tesela (z0) y sin espera entre peticiones: las pruebas de la pasada no descargan el mapa entero.
    private static void UseSmallPrefetch(AppServices services) =>
        services.UpdateSettings(settings => settings with
        {
            MapPrefetchBands = [new MapPrefetchBand(0, 50_000), new MapPrefetchBand(19, 0)],
            MapPrefetchRequestsPerSecond = 1_000,
        });

    private static void CreatePortableTile(TempCollection tmp, int z, int x, int y)
    {
        string directory = Path.Combine(tmp.ArgosDir, "tiles", "esri-dark", z.ToString(), x.ToString());
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, y + ".tile"),
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x33, 0x22, 0x11, 1, 2, 3, 4]);
    }

    private sealed class PngHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Png());
    }

    private sealed class GateHandler : HttpMessageHandler
    {
        private readonly Task _gate;
        private readonly Action _started;

        public GateHandler(Task gate, Action started)
        {
            _gate = gate;
            _started = started;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            _started();
            await _gate.WaitAsync(ct);
            return Png();
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _started;

        public BlockingHandler(TaskCompletionSource started) => _started = started;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            _started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                // La petición tarda un poco en desenrollarse: cerrar debe esperarla.
                await Task.Delay(300);
                throw;
            }

            return Png();
        }
    }

    private static HttpResponseMessage Png() =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x44, 0x55, 0x66, 1, 2, 3, 4]),
        };

    private sealed class TempLocal : IDisposable
    {
        public string Root { get; } =
            Path.Combine(Path.GetTempPath(), "argos-tiles-" + Guid.NewGuid().ToString("N"));

        public TempLocal() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Una caché aún bloqueada no debe hacer fallar la prueba.
            }
        }
    }
}
