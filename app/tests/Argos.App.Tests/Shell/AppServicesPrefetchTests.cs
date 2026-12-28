using System.IO;
using System.Threading;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Shell;

public class AppServicesPrefetchTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task OpenCollection_AfterStartPrefetchOfSamePath_OpensTheSessionOnlyOnce()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        tmp.WriteJpeg("A/1.jpg");
        var opens = new OpenCounter();
        AppServices services = NewServices(tmp, cache, opens);

        services.StartPrefetch(tmp.Root);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        Assert.NotNull(services.Session);
        Assert.Equal(1, services.TryWithDatabase(session => session.Db.Catalog.CountPhotos()));
        Assert.NotNull(services.Thumbs);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollection_OfAnotherPath_OpensItNormallyAndReleasesTheSpeculatedOne()
    {
        using var speculated = new TempCollection();
        using var requested = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        AppServices services = NewServices(requested, cache, opens);

        services.StartPrefetch(speculated.Root);
        await services.OpenCollectionAsync(requested.Root).WaitAsync(Timeout);

        Assert.Equal(2, opens.Opened);
        Assert.Equal(Path.GetFullPath(requested.Root), services.Session!.RootPath);
        // Sin espera: OpenCollectionAsync ya ha esperado a la liberación de la especulada.
        using (CollectionSession again = CollectionSession.Open(speculated.Root))
            Assert.False(again.ReadOnly, "la sesión especulada sigue teniendo el bloqueo de escritor");
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollection_WhenTheSpeculativeOpenFailed_OpensNormallyWithoutErrorDialog()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var dialogs = new FakeDialogService();
        int calls = 0;
        AppServices services = NewServices(tmp, cache, new OpenCounter(), dialogs);
        services.OpenSession = path =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new IOException("la unidad de red no responde");
            return CollectionSession.Open(path);
        };

        services.StartPrefetch(tmp.Root);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Equal(2, calls);
        Assert.NotNull(services.Session);
        Assert.Empty(dialogs.Errors);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task StartPrefetch_ForAMissingFolder_DoesNothing()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        AppServices services = NewServices(tmp, cache, opens);

        services.StartPrefetch(Path.Combine(tmp.Root, "NoExiste"));
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task StartPrefetch_CalledTwice_SpeculatesOnlyTheFirstPath()
    {
        using var first = new TempCollection();
        using var second = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        AppServices services = NewServices(first, cache, opens);

        services.StartPrefetch(first.Root);
        services.StartPrefetch(second.Root);
        await services.OpenCollectionAsync(first.Root).WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task CloseCollection_WithAnUnadoptedSpeculatedSession_ReleasesIt()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        var opens = new OpenCounter();
        AppServices services = NewServices(tmp, cache, opens);

        services.StartPrefetch(tmp.Root);
        await services.CloseCollectionAsync().WaitAsync(Timeout);

        Assert.Equal(1, opens.Opened);
        using CollectionSession again = CollectionSession.Open(tmp.Root);
        Assert.False(again.ReadOnly, "la sesión especulada sigue teniendo el bloqueo de escritor");
    }

    [Fact]
    public async Task OpenCollection_WithPreviousPhotos_DoesNotScanBeforeTheIncrementalDelay()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        await ScanOnePhotoAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = NewServices(tmp, cache, new OpenCounter(), dialogs);
        var delayRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.ScanDelay = (_, ct) =>
        {
            delayRequested.TrySetResult();
            return Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
        };

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await delayRequested.Task.WaitAsync(Timeout);

        Assert.Equal(1, services.TryWithDatabase(session => session.Db.Catalog.CountPhotos()));
        await services.CloseCollectionAsync().WaitAsync(Timeout);
        Assert.Empty(dialogs.Errors);
        Assert.Null(services.CurrentScan);
    }

    [Fact]
    public async Task OpenCollection_WithPreviousPhotos_ScansOnceTheDelayHasPassed()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        await ScanOnePhotoAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = NewServices(tmp, cache, new OpenCounter());
        services.IncrementalScanDelay = TimeSpan.FromMilliseconds(200);

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.True(await WaitUntilAsync(
            () => services.TryWithDatabase(session => session.Db.Catalog.CountPhotos()) == 2),
            "el escaneo diferido no llegó a indexar la foto nueva");
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollection_WhenEmpty_ScansWithoutWaitingForTheDelay()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = NewServices(tmp, cache, new OpenCounter());
        services.IncrementalScanDelay = TimeSpan.FromHours(1);

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Equal(1, services.TryWithDatabase(session => session.Db.Catalog.CountPhotos()));
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollection_AfterOpening_PreloadsPersonPortraitsIntoMemory()
    {
        using var tmp = new TempCollection();
        using var cache = new TempCache();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = NewServices(tmp, cache, new OpenCounter());
        services.IncrementalScanDelay = TimeSpan.FromHours(1);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        Catalog catalog = services.Session!.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long faceId = catalog.InsertFace(new NewFace(catalog.GetPhotos().Single().Id,
            new NormRect(0.1, 0.1, 0.2, 0.2), personId, FaceState.Confirmed, FaceSource.Manual, 0.9));
        catalog.SetPersonCover(personId, faceId);
        services.Session.FaceCrops.Put(faceId, SyntheticJpeg.Encode(24, 24));
        await services.CloseCollectionAsync().WaitAsync(Timeout);

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.True(await WaitUntilAsync(() => services.Thumbs.TryGetCachedFaceCrop(faceId) is not null),
            "el retrato guardado no se precargó en memoria");
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    private static AppServices NewServices(TempCollection tmp, TempCache cache, OpenCounter opens,
        FakeDialogService? dialogs = null)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs ?? new FakeDialogService(),
            localCache: cache.Cache);
        services.OpenSession = opens.Open;
        return services;
    }

    private static async Task ScanOnePhotoAsync(TempCollection tmp)
    {
        tmp.WriteJpeg("A/1.jpg");
        using CollectionSession session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
    }

    private static async Task AssertWriterLockReleasedAsync(string root)
    {
        bool released = await WaitUntilAsync(() =>
        {
            using CollectionSession again = CollectionSession.Open(root);
            return !again.ReadOnly;
        });
        Assert.True(released, "la sesión especulada sigue teniendo el bloqueo de escritor");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(50);
        }

        return condition();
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
        private readonly string _root = Path.Combine(Path.GetTempPath(), "argos-services-cache-" + Guid.NewGuid().ToString("N"));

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
