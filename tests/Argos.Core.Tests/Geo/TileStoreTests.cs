using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Geo;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Geo;

public class TileStoreTests
{
    private static readonly TileSource Source = new("prueba", "https://tiles/{s}/{z}/{x}/{y}{r}.png",
        new[] { "a", "b" }, 20, "© prueba");

    [Fact]
    public async Task SecondRequestComesFromDiskWithoutCallingTheHandler()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(2, 2, 3));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        byte[]? first = await store.GetAsync(2, 2, 3, hiDpi: false, CancellationToken.None);
        byte[]? second = await store.GetAsync(2, 2, 3, hiDpi: false, CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(1, handler.Calls);
        Assert.True(store.TryGetCached(2, 2, 3, hiDpi: false, out byte[]? cached));
        Assert.Equal(first, cached);
        Assert.True(File.Exists(Path.Combine(tmp.Root, "prueba", "2", "2", "3.tile")));
    }

    [Fact]
    public async Task HiDpiUsesThe2xSuffix()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(0, 0, 0));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        await store.GetAsync(0, 0, 0, hiDpi: true, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(tmp.Root, "prueba", "0", "0", "0@2x.tile")));
    }

    [Fact]
    public async Task HttpErrorReturnsNullAndDoesNotRetryImmediately()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        byte[]? first = await store.GetAsync(1, 1, 1, hiDpi: false, CancellationToken.None);
        byte[]? second = await store.GetAsync(1, 1, 1, hiDpi: false, CancellationToken.None);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(1, handler.Calls);
        Assert.False(store.IsOffline);
    }

    [Fact]
    public async Task ThreeFailedNetworkAttemptsMakeItOffline()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => throw new HttpRequestException("sin red"));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        await store.GetAsync(2, 1, 1, hiDpi: false, CancellationToken.None);
        await store.GetAsync(2, 1, 2, hiDpi: false, CancellationToken.None);
        await store.GetAsync(2, 1, 3, hiDpi: false, CancellationToken.None);

        Assert.True(store.IsOffline);
    }

    [Fact]
    public async Task OldestTileIsDeletedWhenTheLimitIsPassed()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(2, 1, 1));
        using var store = new TileStore(Source, tmp.Root, 20, handler);

        await store.GetAsync(2, 1, 1, hiDpi: false, CancellationToken.None);
        string old = Path.Combine(tmp.Root, "prueba", "2", "1", "1.tile");
        File.SetLastAccessTimeUtc(old, DateTime.UtcNow.AddHours(-1));

        await store.GetAsync(2, 1, 2, hiDpi: false, CancellationToken.None);
        await store.EvictionTask!;

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(Path.Combine(tmp.Root, "prueba", "2", "1", "2.tile")));
    }


    [Fact]
    public async Task InvalidPngIsNotCached()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[] { 1, 2, 3 }),
        });
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        byte[]? png = await store.GetAsync(1, 1, 1, hiDpi: false, CancellationToken.None);

        Assert.Null(png);
        Assert.False(File.Exists(Path.Combine(tmp.Root, "prueba", "1", "1", "1.tile")));
        Assert.False(store.IsOffline);
    }

    [Fact]
    public async Task XIsNormalizedAndYOutOfRangeDoesNotUseTheNetwork()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(1, 1, 0));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        Assert.NotNull(await store.GetAsync(1, 3, 0, hiDpi: false, CancellationToken.None));
        Assert.Contains("/1/1/0.png", handler.LastUri!.AbsolutePath);
        Assert.Null(await store.GetAsync(1, 0, 3, hiDpi: false, CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ClientErrorsDoNotMakeItOffline()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None);
        await store.GetAsync(1, 1, 0, hiDpi: false, CancellationToken.None);
        await store.GetAsync(1, 1, 1, hiDpi: false, CancellationToken.None);

        Assert.False(store.IsOffline);
    }

    [Fact]
    public async Task ExistingCacheOverTheLimitIsEvictedOnOpen()
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Root, "prueba", "0", "0");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "0.tile"), Png(0, 0, 0));
        File.WriteAllBytes(Path.Combine(directory, "1.tile"), Png(0, 0, 1));

        var handler = new FakeHandler(_ => Response(0, 0, 0));
        using var store = new TileStore(Source, tmp.Root, 20, handler);
        await store.EvictionTask!;

        string[] remaining = Directory.GetFiles(directory, "*.tile");
        Assert.Single(remaining);
    }

    [Fact]
    public async Task JpegTilesAreAcceptedAndCached()
    {
        using var tmp = new TempDir();
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(jpeg) });
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        Assert.Equal(jpeg, await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));
        Assert.True(store.TryGetCached(1, 0, 0, hiDpi: false, out _));
    }

    [Fact]
    public async Task ZoomAboveTheSourceMaximumDoesNotUseTheNetwork()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(3, 0, 0));
        using var store = new TileStore(Source with { MaxZoom = 2 }, tmp.Root, 10_000, handler);

        Assert.Equal(2, store.MaxZoom);
        Assert.Null(await store.GetAsync(3, 0, 0, hiDpi: false, CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task SourceWithoutRetinaTilesIgnoresHiDpi()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(0, 0, 0));
        using var store = new TileStore(Source with { UrlTemplate = "https://tiles/{z}/{y}/{x}" }, tmp.Root, 10_000, handler);

        await store.GetAsync(0, 0, 0, hiDpi: true, CancellationToken.None);

        Assert.Equal("/0/0/0", handler.LastUri!.AbsolutePath);
        Assert.True(File.Exists(Path.Combine(tmp.Root, "prueba", "0", "0", "0.tile")));
        Assert.True(store.TryGetCached(0, 0, 0, hiDpi: false, out _));
    }

    [Fact]
    public async Task WarningTileIsTreatedAsFailureAndNotCached()
    {
        using var tmp = new TempDir();
        byte[] warning = [0xFF, 0xD8, 0xFF, 0xE0, 9, 9, 9, 9];
        string hash = Convert.ToHexString(SHA256.HashData(warning));
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(warning),
        });
        using var store = new TileStore(Source with { WarningHashes = [hash] }, tmp.Root, 10_000, handler);

        byte[]? tile = await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None);

        Assert.Null(tile);
        Assert.False(File.Exists(Path.Combine(tmp.Root, "prueba", "1", "0", "0.tile")));
    }

    [Fact]
    public async Task WarningTileAlreadyOnDiskIsNotReturned()
    {
        using var tmp = new TempDir();
        byte[] warning = [0xFF, 0xD8, 0xFF, 0xE0, 7, 7, 7, 7];
        string directory = Path.Combine(tmp.Root, "prueba", "1", "0");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "0.tile"), warning);
        string hash = Convert.ToHexString(SHA256.HashData(warning));
        var handler = new FakeHandler(_ => Response(1, 0, 0));
        using var store = new TileStore(Source with { WarningHashes = [hash] }, tmp.Root, 10_000, handler);

        Assert.False(store.TryGetCached(1, 0, 0, hiDpi: false, out _));
        byte[]? fresh = await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None);

        Assert.Equal(Png(1, 0, 0), fresh);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RequestsUseHttp2WithFallbackToHttp11()
    {
        using var tmp = new TempDir();
        var handler = new VersionHandler();
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        await store.GetAsync(0, 0, 0, hiDpi: false, CancellationToken.None);

        Assert.Equal(HttpVersion.Version20, handler.Version);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, handler.Policy);
    }

    [Fact]
    public async Task CachedTileIsReadWithoutWaitingForTheDownloadSemaphore()
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Root, "prueba", "1", "0");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "0.tile"), Png(1, 0, 0));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        var saturated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new GateHandler(gate.Task, () =>
        {
            if (Interlocked.Increment(ref started) >= 16)
                saturated.TrySetResult();
        });
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        var downloads = new List<Task<byte[]?>>();
        for (int index = 0; index < 20; index++)
            downloads.Add(store.GetAsync(2, index, 0, hiDpi: false, CancellationToken.None));

        await saturated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(store.TryGetCached(1, 0, 0, hiDpi: false, out _));
        byte[]? cached = await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(Png(1, 0, 0), cached);

        gate.SetResult();
        await Task.WhenAll(downloads).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task TileHeldOpenByAReaderIsNotAWriteFailure()
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Root, "prueba", "1", "0");
        string path = Path.Combine(directory, "0.tile");
        FileStream? reader = null;
        var handler = new FakeHandler(_ =>
        {
            // Un lector tiene la tesela abierta justo cuando el mapa va a reemplazarla.
            Directory.CreateDirectory(directory);
            reader = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            reader.Write(Png(1, 0, 0));
            reader.Flush();
            return Response(1, 0, 0);
        });
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        byte[]? tile = await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None);

        Assert.Equal(Png(1, 0, 0), tile);
        reader!.Dispose();
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task WriteFailureThrowsAndDeletesTheOrphanTemp()
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Root, "prueba", "1", "0");
        Directory.CreateDirectory(directory);
        // Un directorio donde debería ir el fichero: la escritura del .tmp funciona y el movimiento falla.
        Directory.CreateDirectory(Path.Combine(directory, "0.tile"));
        var handler = new FakeHandler(_ => Response(1, 0, 0));
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        var error = await Assert.ThrowsAsync<TileCacheWriteException>(
            () => store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));

        Assert.Equal(Png(1, 0, 0), error.Content);
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void UnlimitedCacheIsNotMeasuredOnOpen()
    {
        using var tmp = new TempDir();
        string directory = Path.Combine(tmp.Root, "prueba", "0", "0");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "0.tile"), Png(0, 0, 0));
        var handler = new FakeHandler(_ => Response(0, 0, 0));

        using var store = new TileStore(Source, tmp.Root, long.MaxValue, handler);

        Assert.Equal(0, store.CacheBytes);
        Assert.Null(store.EvictionTask);
    }

    [Fact]
    public async Task RequestsAfterDisposeReturnNullInsteadOfThrowing()
    {
        using var tmp = new TempDir();
        var handler = new FakeHandler(_ => Response(0, 0, 0));
        var store = new TileStore(Source, tmp.Root, 10_000, handler);
        store.Dispose();

        Assert.Null(await store.GetAsync(0, 0, 0, hiDpi: false, CancellationToken.None));
    }

    [Fact]
    public async Task RetryAfterIsExposedFor429AndClearedOnSuccess()
    {
        using var tmp = new TempDir();
        int calls = 0;
        var handler = new FakeHandler(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return limited;
            }

            return Response(0, 0, 0);
        });
        using var store = new TileStore(Source, tmp.Root, 10_000, handler);

        Assert.Null(await store.GetAsync(0, 0, 0, hiDpi: false, CancellationToken.None));
        Assert.NotNull(store.RetryAfter);
        Assert.True(store.RetryAfter!.Value >= TimeSpan.FromSeconds(7));

        Assert.NotNull(await store.GetAsync(1, 0, 0, hiDpi: false, CancellationToken.None));
        Assert.Null(store.RetryAfter);
    }

    [Fact]
    public void DefaultSourcesDoNotUseCarto()
    {
        foreach (TileSource source in new[] { TileSource.Dark, TileSource.Light })
        {
            Assert.DoesNotContain("cartocdn", source.UrlTemplate, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(source.Labels);
            Assert.DoesNotContain(source.Name, TileSource.RetiredCacheNames);
        }
    }

    private static HttpResponseMessage Response(int z, int x, int y)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Png(z, x, y)),
        };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        return response;
    }

    private static byte[] Png(int z, int x, int y) =>
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)z, (byte)x, (byte)y, 1, 2, 3, 4, 5 };

    private sealed class VersionHandler : HttpMessageHandler
    {
        public Version? Version { get; private set; }

        public HttpVersionPolicy? Policy { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Version = request.Version;
            Policy = request.VersionPolicy;
            return Task.FromResult(Response(0, 0, 0));
        }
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
            return Response(2, 0, 0);
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public int Calls { get; private set; }

        public Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastUri = request.RequestUri;
            return Task.FromResult(_respond(request));
        }
    }
}
