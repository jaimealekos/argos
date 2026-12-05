using System.IO;
using System.Threading;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Xunit;

namespace Argos.App.Tests.Shell;

public class CollectionPrefetcherTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task TakeAsync_WithSamePathInOtherCase_ReturnsTheSessionOpenedOnce()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        using var prefetcher = new CollectionPrefetcher(opens.Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        PrefetchedCollection? taken = await prefetcher.TakeAsync(tmp.Root.ToUpperInvariant()).WaitAsync(Timeout);

        Assert.NotNull(taken);
        Assert.Equal(1, opens.Opened);
        Assert.Equal(Path.GetFullPath(tmp.Root), taken!.Session.RootPath);
        Assert.Null(await prefetcher.TakeAsync(tmp.Root));
        Release(taken);
    }

    [Fact]
    public async Task TakeAsync_WithOtherPath_ReturnsNullAndReleasesTheSpeculatedSession()
    {
        using var tmp = new TempCollection();
        using var other = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        using var prefetcher = new CollectionPrefetcher(opens.Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        PrefetchedCollection? taken = await prefetcher.TakeAsync(other.Root).WaitAsync(Timeout);
        await prefetcher.ReleaseAsync().WaitAsync(Timeout);

        Assert.Null(taken);
        Assert.Equal(1, opens.Opened);
        AssertWriterLockReleased(tmp.Root);
    }

    [Fact]
    public async Task TakeAsync_WhenOpenThrows_ReturnsNull()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        using var prefetcher = new CollectionPrefetcher(
            _ => throw new IOException("la unidad de red no responde"), cache.Cache);

        prefetcher.Start(tmp.Root);

        Assert.Null(await prefetcher.TakeAsync(tmp.Root).WaitAsync(Timeout));
    }

    [Fact]
    public async Task TakeAsync_WithoutStart_ReturnsNull()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        using var prefetcher = new CollectionPrefetcher(new OpenCounter().Open, cache.Cache);

        Assert.Null(await prefetcher.TakeAsync(tmp.Root).WaitAsync(Timeout));
    }

    [Fact]
    public async Task Start_CalledTwice_OpensOnce()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        using var prefetcher = new CollectionPrefetcher(opens.Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        prefetcher.Start(tmp.Root);
        PrefetchedCollection? taken = await prefetcher.TakeAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        Release(taken);
    }

    [Fact]
    public async Task Dispose_WithoutAdopting_ReleasesTheSession()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        var prefetcher = new CollectionPrefetcher(opens.Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        prefetcher.Dispose();
        await prefetcher.ReleaseAsync().WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        AssertWriterLockReleased(tmp.Root);
    }

    [Fact]
    public async Task TakeAsync_AfterOpening_PreloadsTheLandingThumbnailsIntoMemory()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        long[] ids = await SeedThumbnailsAsync(tmp);
        cache.Cache.WriteLanding(tmp.Root, new LandingSnapshot(new[] { ids[1], ids[2] }, ids[0]));
        using var prefetcher = new CollectionPrefetcher(new OpenCounter().Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        PrefetchedCollection? taken = await prefetcher.TakeAsync(tmp.Root).WaitAsync(Timeout);
        await taken!.Thumbs.RunInBackground(_ => { }).WaitAsync(Timeout);

        foreach (long id in ids)
            Assert.NotNull(taken.Thumbs.TryGetCached(id));
        Release(taken);
    }

    [Fact]
    public async Task TakeAsync_WithoutLanding_StillOpensAndDoesNotFail()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        using var prefetcher = new CollectionPrefetcher(new OpenCounter().Open, cache.Cache);

        prefetcher.Start(tmp.Root);
        PrefetchedCollection? taken = await prefetcher.TakeAsync(tmp.Root).WaitAsync(Timeout);
        await taken!.Thumbs.RunInBackground(_ => { }).WaitAsync(Timeout);

        Assert.NotNull(taken.Session);
        Release(taken);
    }

    private static async Task<long[]> SeedThumbnailsAsync(TempCollection tmp)
    {
        using CollectionSession session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] ids = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        using var loader = new ThumbnailLoader(session);
        await loader.PregenerateAsync(ids).WaitAsync(Timeout);
        return ids;
    }

    private static void Release(PrefetchedCollection? taken)
    {
        if (taken is null)
            return;

        taken.Thumbs.Dispose();
        taken.Thumbs.WaitForExit(Timeout);
        taken.Session.Dispose();
    }

    private static void AssertWriterLockReleased(string root)
    {
        using CollectionSession again = CollectionSession.Open(root);
        Assert.False(again.ReadOnly, "la sesión especulada sigue teniendo el bloqueo de escritor");
    }

    private sealed class OpenCounter
    {
        private int _opened;

        public int Opened => Volatile.Read(ref _opened);

        public CollectionSession Open(string path)
        {
            Interlocked.Increment(ref _opened);
            return CollectionSession.Open(path);
        }
    }

    private sealed class TempCache : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "argos-prefetch-cache-" + Guid.NewGuid().ToString("N"));

        public TempCache()
        {
            Cache = new LocalCache(_root);
        }

        public LocalCache Cache { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
