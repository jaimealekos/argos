using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Geo;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Geo;

/// <summary>Precarga de teselas del mapa (tarea 98), sin red: descargador falso sobre disco temporal.</summary>
public class TilePrefetcherTests
{
    private static readonly TileSource Source = new("prueba", "https://tiles/{z}/{x}/{y}.png", [], 19, "© prueba");

    [Fact]
    public void ComputeTilesDoesNotRepeatTilesBetweenNearbyPhotos()
    {
        var options = new TilePrefetchOptions([new(8, 50_000), new(12, 10_000), new(15, 2_000), new(19, 400)]);
        GeoPoint[] one = [new(1, 40.3899, -3.6589, 0)];
        GeoPoint[] repeated = [one[0], new(2, 40.3899, -3.6589, 0), new(3, 40.3901, -3.6591, 0)];

        var single = TilePrefetcher.ComputeTiles(one, options, 0, 12);
        var several = TilePrefetcher.ComputeTiles(repeated, options, 0, 12);

        Assert.Equal(single.Count, single.Distinct().Count());
        Assert.Equal(single, several);
    }

    [Fact]
    public void RadiusShrinksWhenZoomingIn()
    {
        var options = new TilePrefetchOptions([new(8, 50_000), new(12, 10_000), new(15, 2_000), new(19, 400)]);
        GeoPoint[] point = [new(1, 40.0, -3.0, 0)];

        int wide = TilePrefetcher.ComputeTiles(point, options, 12, 12).Count;
        int close = TilePrefetcher.ComputeTiles(point, options, 13, 13).Count;

        Assert.True(wide > close, $"El radio debería encoger: {wide} teselas en z12 y {close} en z13.");
        Assert.Equal(400, options.RadiusFor(19));
        Assert.Equal(2_000, options.RadiusFor(15));
    }

    [Fact]
    public async Task RunDownloadsExactlyTheTilesOfTheSetOnce()
    {
        using var tmp = new TempDir();
        var handler = new RecordingHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(12, 2_000)], MaxZoom: 12);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0), new(2, 40.001, -3.001, 0)];
        var expected = TilePrefetcher.ComputeTiles(points, options, 0, 12);

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 12)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult result = await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.Equal(expected.Count, result.Total);
        Assert.Equal(expected.Count, result.Downloaded);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Equal(expected.Count, handler.Requests.Count);
        Assert.Equal(expected.Count, handler.Requests.Distinct().Count());
        Assert.Equal(expected.OrderBy(tile => tile.Zoom).ThenBy(tile => tile.X).ThenBy(tile => tile.Y),
            handler.Requests.OrderBy(tile => tile.Zoom).ThenBy(tile => tile.X).ThenBy(tile => tile.Y));
    }

    [Fact]
    public async Task SecondRunSkipsEverythingAlreadyDownloaded()
    {
        using var tmp = new TempDir();
        var handler = new RecordingHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(12, 2_000)], MaxZoom: 12);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];

        var first = new TilePrefetcher([new TilePrefetchTarget(store, 0, 12)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult firstResult = await first.RunAsync(points, null, CancellationToken.None);
        handler.Reset();

        var second = new TilePrefetcher([new TilePrefetchTarget(store, 0, 12)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult secondResult = await second.RunAsync(points, null, CancellationToken.None);

        Assert.Equal(firstResult.Total, secondResult.Total);
        Assert.Equal(0, secondResult.Downloaded);
        Assert.Equal(firstResult.Total, secondResult.Skipped);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RunStopsPolitelyWhenTheNetworkFails()
    {
        using var tmp = new TempDir();
        var handler = new FailingHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(6, 50_000)], MaxZoom: 6);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 6)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult result = await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.False(result.Total == result.Failed, "La precarga debería pararse al quedarse sin red.");
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(3, result.Failed);
        Assert.Equal(0, result.Downloaded);
    }

    [Fact]
    public async Task CancellationStopsThePrefetch()
    {
        using var tmp = new TempDir();
        var handler = new RecordingHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(12, 2_000)], MaxZoom: 12);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 12)], options);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => prefetcher.RunAsync(points, null, cts.Token));
    }

    [Fact]
    public async Task ReadRootsAreSearchedInOrderAndWritesGoToTheWriteRoot()
    {
        using var write = new TempDir();
        using var collection = new TempDir();
        var handler = new RecordingHandler();
        byte[] fromCollection = Png(3, 0, 0);
        WriteTile(collection.Root, 3, 0, 0, fromCollection);

        using var store = new TileStore(Source, write.Root, 10_000_000, handler,
            [collection.Root, write.Root]);

        Assert.True(store.TryGetCached(3, 0, 0, hiDpi: false, out byte[]? cached));
        Assert.Equal(fromCollection, cached);
        Assert.Empty(handler.Requests);

        byte[]? fresh = await store.GetAsync(4, 1, 1, hiDpi: false, CancellationToken.None);
        Assert.NotNull(fresh);
        Assert.True(File.Exists(Path.Combine(write.Root, "prueba", "4", "1", "1.tile")));
        Assert.False(File.Exists(Path.Combine(collection.Root, "prueba", "4", "1", "1.tile")));
    }

    [Fact]
    public async Task ReadOnlyStoreReadsTheCollectionButWritesOnlyToTheWriteRoot()
    {
        using var local = new TempDir();
        using var collection = new TempDir();
        var handler = new RecordingHandler();
        byte[] fromCollection = Png(5, 2, 3);
        WriteTile(collection.Root, 5, 2, 3, fromCollection);

        using var store = new TileStore(Source, local.Root, 10_000_000, handler,
            [collection.Root, local.Root]);

        Assert.True(store.TryGetCached(5, 2, 3, hiDpi: false, out byte[]? cached));
        Assert.Equal(fromCollection, cached);
        Assert.Empty(handler.Requests);

        Assert.NotNull(await store.GetAsync(6, 1, 1, hiDpi: false, CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(local.Root, "prueba", "6", "1", "1.tile")));
        Assert.False(File.Exists(Path.Combine(collection.Root, "prueba", "6", "1", "1.tile")));
    }

    [Fact]
    public void ComputeTilesClampsTheLatitudeToWebMercator()
    {
        var options = new TilePrefetchOptions([new(8, 50_000), new(12, 10_000)]);
        GeoPoint[] outside = [new(1, 89.9, -3.0, 0)];
        GeoPoint[] limit = [new(1, WebMercator.MaxLat, -3.0, 0)];

        var clamped = TilePrefetcher.ComputeTiles(outside, options, 0, 12);
        var reference = TilePrefetcher.ComputeTiles(limit, options, 0, 12);

        Assert.Equal(reference, clamped);
    }

    [Fact]
    public void XRangeWithDeltaJustUnderAHalfCoversTheWorldOnlyOnce()
    {
        // En el zoom 3 (8 columnas), un delta de 0,46875 deja el barrido a 7,5 columnas del centro
        // 4,5: los enteros llegarían a 8 y darían side + 1 columnas sin el tope.
        (long min, long max) = TilePrefetcher.XRange(0.5625, 0.46875, 8);

        Assert.Equal(8, max - min + 1);
    }

    [Fact]
    public void TilesWithDeltaJustUnderAHalfCoverTheWholeRowOnce()
    {
        double radius = 0.46875 * 40_075_016.686;
        var options = new TilePrefetchOptions([new(3, radius)], MaxZoom: 3);
        GeoPoint[] points = [new(1, 0, 22.5, 0)];

        var tiles = TilePrefetcher.ComputeTiles(points, options, 3, 3);

        int columns = tiles.Select(tile => tile.X).Distinct().Count();
        Assert.Equal(64, tiles.Count);
        Assert.Equal(8, columns);
    }

    [Fact]
    public void ComputeTilesCapsHugeRangesToTheWorld()
    {
        var options = new TilePrefetchOptions([new(5, 10_000_000_000_000)]);
        GeoPoint[] point = [new(1, 0, 0, 0)];

        var watch = Stopwatch.StartNew();
        int count = TilePrefetcher.ComputeTiles(point, options, 0, 5).Count;
        watch.Stop();

        Assert.Equal(1 + 4 + 16 + 64 + 256 + 1_024, count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1),
            $"Un radio enorme no debe recorrer el mundo varias veces ({watch.Elapsed.TotalSeconds:0.00} s).");
    }

    [Fact]
    public async Task FailuresWaitTheIntervalAndGrowingBackoffStopsThePass()
    {
        using var tmp = new TempDir();
        var handler = new StatusHandler(HttpStatusCode.NotFound);
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(6, 50_000)], MaxZoom: 6, MaxRequestsPerSecond: 2);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];
        var delays = new List<TimeSpan>();

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 6)], options)
        {
            Delay = (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            },
        };
        TilePrefetchResult result = await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.True(result.Total > TilePrefetcher.MaxConsecutiveFailures);
        Assert.Equal(TilePrefetcher.MaxConsecutiveFailures, result.Failed);
        Assert.Equal(result.Failed, handler.Requests.Count);
        Assert.True(delays.Count >= 3);
        Assert.Equal(TimeSpan.FromMilliseconds(500), delays[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(500), delays[1]);
        Assert.True(delays[2] > delays[1], "La espera debe crecer a partir de la tercera racha.");
    }

    [Fact]
    public async Task RetryAfterIsRespectedOnTooManyRequests()
    {
        using var tmp = new TempDir();
        var handler = new RetryAfterHandler(TimeSpan.FromSeconds(2));
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(0, 50_000)], MaxZoom: 0, MaxRequestsPerSecond: 100);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];
        var delays = new List<TimeSpan>();

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 0)], options)
        {
            Delay = (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            },
        };
        await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.Single(delays);
        Assert.True(delays[0] >= TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AlreadyDownloadedTilesAreSkippedWithoutReadingThem()
    {
        using var tmp = new TempDir();
        var handler = new RecordingHandler();
        string directory = Path.Combine(tmp.Root, "prueba", "0", "0");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "0.tile");
        File.WriteAllBytes(path, Png(0, 0, 0));
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(0, 50_000)], MaxZoom: 0);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];

        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 0)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult result = await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Downloaded);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task WriteFailureStopsThePrefetch()
    {
        using var tmp = new TempDir();
        // Un fichero donde debería estar la carpeta hace fallar la escritura de la caché.
        File.WriteAllText(Path.Combine(tmp.Root, "prueba"), "no es una carpeta");
        var handler = new RecordingHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000_000, handler);
        var options = new TilePrefetchOptions([new(6, 50_000)], MaxZoom: 6);
        GeoPoint[] points = [new(1, 40.0, -3.0, 0)];
        var prefetcher = new TilePrefetcher([new TilePrefetchTarget(store, 0, 6)], options)
        {
            Delay = static (_, _) => Task.CompletedTask,
        };
        TilePrefetchResult result = await prefetcher.RunAsync(points, progress: null, CancellationToken.None);

        Assert.True(result.Total > 1);
        Assert.Equal(1, result.Failed);
        Assert.Single(handler.Requests);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    private static void WriteTile(string root, int z, int x, int y, byte[] bytes)
    {
        string directory = Path.Combine(root, "prueba", z.ToString(), x.ToString());
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, y + ".tile"), bytes);
    }

    private static byte[] Png(int z, int x, int y) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)z, (byte)x, (byte)y, 1, 2, 3, 4];

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(int Zoom, int X, int Y)> Requests { get; } = new();

        public void Reset() => Requests.Clear();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string[] parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            Requests.Add((int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2].Split('.')[0])));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Png(int.Parse(parts[0]), int.Parse(parts[1]), 0)),
            });
        }
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        public List<int> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(1);
            throw new HttpRequestException("sin red");
        }
    }

    private sealed class StatusHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;

        public StatusHandler(HttpStatusCode status) => _status = status;

        public List<int> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(1);
            return Task.FromResult(new HttpResponseMessage(_status));
        }
    }

    private sealed class RetryAfterHandler : HttpMessageHandler
    {
        private readonly TimeSpan _wait;
        private int _calls;

        public RetryAfterHandler(TimeSpan wait) => _wait = wait;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(_wait);
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Png(0, 0, 0)),
            });
        }
    }
}
