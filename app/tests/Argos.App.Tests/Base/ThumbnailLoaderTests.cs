using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Base;

public class ThumbnailLoaderTests
{
    [Fact]
    public async Task Request_ThreePhotos_InvokesOnReadyWithFrozenBitmaps()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] photoIds = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        Assert.Equal(3, photoIds.Length);

        var bitmaps = new List<BitmapSource>();
        bool allFrozen = true;
        bool completed = false;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            ThumbnailLoader? loader = null;
            try
            {
                loader = new ThumbnailLoader(session);
                int remaining = photoIds.Length;
                var done = new ManualResetEventSlim();

                foreach (long id in photoIds)
                {
                    loader.Request(id, bitmap =>
                    {
                        if (!bitmap.IsFrozen)
                            allFrozen = false;
                        lock (bitmaps)
                            bitmaps.Add(bitmap);
                        if (Interlocked.Decrement(ref remaining) == 0)
                            done.Set();
                    });
                }

                completed = StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                loader?.Dispose();
            }
        }, TimeSpan.FromSeconds(30));

        Assert.Null(failure);
        Assert.True(completed, "No llegaron las tres miniaturas.");
        Assert.Equal(3, bitmaps.Count);
        Assert.True(allFrozen);
    }

    [Fact]
    public async Task Request_ThenTryGetCached_ReturnsFrozenBitmap()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        BitmapSource? cached = null;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.Request(photoId, _ => done.Set());
            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
            cached = loader.TryGetCached(photoId);
        }, TimeSpan.FromSeconds(30));

        Assert.NotNull(cached);
        Assert.True(cached!.IsFrozen);
    }

    [Fact]
    public async Task Invalidate_RemovesCachedBitmap()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.Request(photoId, _ => done.Set());
            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
            Assert.NotNull(loader.TryGetCached(photoId));

            loader.Invalidate(new[] { photoId });
            Assert.Null(loader.TryGetCached(photoId));
        }, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Request_SamePhotoTwice_AfterCached_CallsBothCallbacks()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        int calls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var first = new ManualResetEventSlim();
            loader.Request(photoId, _ => { Interlocked.Increment(ref calls); first.Set(); });
            StaPump.PumpUntil(dispatcher, () => first.IsSet, TimeSpan.FromSeconds(20));

            var second = new ManualResetEventSlim();
            loader.Request(photoId, _ => { Interlocked.Increment(ref calls); second.Set(); });
            StaPump.PumpUntil(dispatcher, () => second.IsSet, TimeSpan.FromSeconds(20));
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Request_SamePhotoTwice_WhilePending_CallsBothCallbacks()
    {
        using var tmp = new TempCollection();
        // Imagen grande: la carga tarda lo suficiente para que las dos peticiones coexistan.
        tmp.WriteJpeg("A/1.jpg", 2000, 1500);

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        int firstCalls = 0;
        int secondCalls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            loader.Request(photoId, _ => Interlocked.Increment(ref firstCalls));
            loader.Request(photoId, _ => Interlocked.Increment(ref secondCalls));
            StaPump.PumpUntil(dispatcher,
                () => Volatile.Read(ref firstCalls) > 0 && Volatile.Read(ref secondCalls) > 0,
                TimeSpan.FromSeconds(20));
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(1, firstCalls);
        Assert.Equal(1, secondCalls);
    }

    [Fact]
    public async Task Request_MissingPhoto_NeverCallsBack()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;
        session.Db.Catalog.SetMissing(photoId, true);

        int calls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            loader.Request(photoId, _ => Interlocked.Increment(ref calls));
            StaPump.PumpUntil(dispatcher, () => false, TimeSpan.FromMilliseconds(500));
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Cancel_WhileQueued_DoesNotCallBack()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        // Imágenes grandes: mantienen ocupados a los cuatro hilos mientras se cancela el objetivo.
        tmp.WriteJpeg("B/1.jpg", 2000, 1500);
        tmp.WriteJpeg("B/2.jpg", 2000, 1500);
        tmp.WriteJpeg("B/3.jpg", 2000, 1500);
        tmp.WriteJpeg("B/4.jpg", 2000, 1500);

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] ids = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        Assert.Equal(5, ids.Length);

        long target = ids[0];
        long[] blockers = ids.Skip(1).ToArray();

        int targetCalls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            int remaining = blockers.Length;

            // Con la cola retenida ningún trabajador recoge el objetivo antes de cancelarlo.
            using (loader.HoldQueue())
            {
                ThumbnailRequest request = loader.Request(target, _ => Interlocked.Increment(ref targetCalls));
                foreach (long id in blockers)
                    loader.Request(id, _ => { if (Interlocked.Decrement(ref remaining) == 0) done.Set(); });

                loader.Cancel(request);
            }

            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(30));
        }, TimeSpan.FromSeconds(40));

        Assert.Equal(0, targetCalls);
    }

    [Fact]
    public async Task Cancel_OneOfTwoRequestsForSamePhoto_DeliversToTheOther()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        int firstCalls = 0;
        int secondCalls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            using (loader.HoldQueue())
            {
                ThumbnailRequest first = loader.Request(photoId, _ => Interlocked.Increment(ref firstCalls));
                loader.Request(photoId, _ =>
                {
                    Interlocked.Increment(ref secondCalls);
                    done.Set();
                });

                loader.Cancel(first);
            }

            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(0, firstCalls);
        Assert.Equal(1, secondCalls);
    }

    [Fact]
    public async Task Cancel_AllRequestsForSamePhoto_DoesNotDeliver()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        int calls = 0;
        bool cached = true;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            using (loader.HoldQueue())
            {
                ThumbnailRequest first = loader.Request(photoId, _ => Interlocked.Increment(ref calls));
                ThumbnailRequest second = loader.Request(photoId, _ => Interlocked.Increment(ref calls));
                loader.Cancel(first);
                loader.Cancel(second);
            }

            StaPump.PumpUntil(dispatcher, () => false, TimeSpan.FromMilliseconds(500));
            cached = loader.TryGetCached(photoId) is not null;
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(0, calls);
        Assert.False(cached);
    }

    [Fact]
    public async Task RequestAfterCancel_SamePhotoWhileOldEntryQueued_DeliversOnce()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        int calls = 0;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            using (loader.HoldQueue())
            {
                // La entrada cancelada sigue en la pila LIFO; la nueva petición añade otra.
                ThumbnailRequest first = loader.Request(photoId, _ => Interlocked.Increment(ref calls));
                loader.Cancel(first);
                loader.Request(photoId, _ =>
                {
                    Interlocked.Increment(ref calls);
                    done.Set();
                });
            }

            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
            StaPump.PumpUntil(dispatcher, () => false, TimeSpan.FromMilliseconds(500));
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task WaitForExit_AfterDispose_WaitsForWorkers()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        var loader = new ThumbnailLoader(session);
        loader.Request(photoId, _ => { });

        loader.Dispose();

        Assert.True(loader.WaitForExit(TimeSpan.FromSeconds(20)));
        Assert.True(loader.WorkersFinished, "los hilos de carga siguen vivos tras WaitForExit");
    }

    [Fact]
    public async Task Dispose_WithQueuedRequests_DoesNotCallBackAfterWorkersExit()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 6; i++)
            tmp.WriteJpeg($"A/{i}.jpg", 2000, 1500);
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        int calls = 0;
        StaPump.Run(dispatcher =>
        {
            var loader = new ThumbnailLoader(session);
            foreach (long id in session.Db.Catalog.GetPhotos().Select(photo => photo.Id))
                loader.Request(id, _ => Interlocked.Increment(ref calls));

            loader.Dispose();
            Assert.True(loader.WaitForExit(TimeSpan.FromSeconds(20)));
            Assert.True(loader.WorkersFinished);

            // Lo que ya estaba entregado al despachador puede llegar; nada nuevo después.
            StaPump.PumpUntil(dispatcher, () => false, TimeSpan.FromMilliseconds(200));
            int settled = Volatile.Read(ref calls);
            StaPump.PumpUntil(dispatcher, () => false, TimeSpan.FromMilliseconds(300));
            Assert.Equal(settled, Volatile.Read(ref calls));
        }, TimeSpan.FromSeconds(40));
    }

    [Fact]
    public void Constructor_WithZeroCapacity_Throws()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ThumbnailLoader(session, cacheCapacity: 0));
    }

    [Fact]
    public async Task RequestMany_VisibleBatch_CallsOnReadyOnceWithFrozenBitmaps()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 8; i++)
            tmp.WriteJpeg($"A/{i}.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] ids = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        Assert.Equal(8, ids.Length);

        int callbacks = 0;
        List<BitmapSource>? received = null;
        bool completed = false;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.RequestMany(ids, bitmaps =>
            {
                Interlocked.Increment(ref callbacks);
                received = bitmaps.ToList();
                done.Set();
            });
            completed = StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(30));
        }, TimeSpan.FromSeconds(40));

        Assert.True(completed, "No llegó el lote de miniaturas.");
        Assert.Equal(1, callbacks);
        Assert.NotNull(received);
        Assert.Equal(ids.Length, received!.Count);
        Assert.All(received, bitmap => Assert.True(bitmap.IsFrozen));
    }

    [Fact]
    public async Task RequestMany_PopulatesCacheSoSecondCallIsInstant()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] ids = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.RequestMany(ids, _ => done.Set());
            Assert.True(StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(30)));

            foreach (long id in ids)
                Assert.NotNull(loader.TryGetCached(id));
        }, TimeSpan.FromSeconds(40));
    }

    [Fact]
    public async Task RequestMany_EmptyList_CallsOnReadyOnceWithNoBitmaps()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        int callbacks = 0;
        int count = -1;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.RequestMany(Array.Empty<long>(), bitmaps =>
            {
                Interlocked.Increment(ref callbacks);
                count = bitmaps.Count;
                done.Set();
            });
            StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(30));
        }, TimeSpan.FromSeconds(40));

        Assert.Equal(1, callbacks);
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task LruCache_EvictsLeastRecentlyUsed_WhenCapacityExceeded()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long[] ids = session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session, cacheCapacity: 1);

            var first = new ManualResetEventSlim();
            loader.Request(ids[0], _ => first.Set());
            Assert.True(StaPump.PumpUntil(dispatcher, () => first.IsSet, TimeSpan.FromSeconds(30)));
            Assert.NotNull(loader.TryGetCached(ids[0]));

            var second = new ManualResetEventSlim();
            loader.Request(ids[1], _ => second.Set());
            Assert.True(StaPump.PumpUntil(dispatcher, () => second.IsSet, TimeSpan.FromSeconds(30)));

            Assert.Null(loader.TryGetCached(ids[0]));
            Assert.NotNull(loader.TryGetCached(ids[1]));
        }, TimeSpan.FromSeconds(40));
    }

    [Fact]
    public async Task Pregenerate_GeneratesMissingThumbnailsWithoutCallbacks()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 5; i++)
            tmp.WriteJpeg($"A/{i}.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        Photo[] photos = session.Db.Catalog.GetPhotos().ToArray();
        long[] ids = photos.Select(photo => photo.Id).ToArray();

        using var loader = new ThumbnailLoader(session);
        await loader.PregenerateAsync(ids).WaitAsync(TimeSpan.FromSeconds(60));

        foreach (Photo photo in photos)
            Assert.NotNull(session.Thumbs.Get(photo.Id, photo.MtimeUtc));
    }

    [Fact]
    public async Task GetFaceCrop_WithoutStoredCrop_RecropsFromPhotoAndStores()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        Photo photo = session.Db.Catalog.GetPhotos().Single();
        long faceId = session.Db.Catalog.InsertFace(new NewFace(photo.Id,
            new NormRect(0.1, 0.1, 0.4, 0.4), null, FaceState.Unconfirmed, FaceSource.Detector, 0.9));

        using var loader = new ThumbnailLoader(session);
        BitmapSource? first = loader.GetFaceCrop(faceId);
        BitmapSource? second = loader.GetFaceCrop(faceId);

        Assert.NotNull(first);
        Assert.True(first!.IsFrozen);
        Assert.NotNull(second);
        Assert.NotNull(session.FaceCrops.Get(faceId));
    }

    [Fact]
    public async Task ReadOnlySession_GeneratesThumbnailAndCropWithoutWritingCaches()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        long photoId;
        long mtime;
        long faceId;
        using (CollectionSession writable = CollectionSession.Open(tmp.Root))
        {
            await new CollectionScanner(writable).ScanAsync(null, CancellationToken.None);
            Photo photo = writable.Db.Catalog.GetPhotos().Single();
            photoId = photo.Id;
            mtime = photo.MtimeUtc;
            faceId = writable.Db.Catalog.InsertFace(new NewFace(photoId,
                new NormRect(0.1, 0.1, 0.4, 0.4), null, FaceState.Unconfirmed, FaceSource.Detector, 0.9));
        }

        using var session = CollectionSession.Open(tmp.Root, new CollectionOpenOptions(ForceReadOnly: true));
        BitmapSource? thumbnail = null;
        BitmapSource? crop = null;
        string? error = null;
        StaPump.Run(dispatcher =>
        {
            using var loader = new ThumbnailLoader(session);
            var done = new ManualResetEventSlim();
            loader.Request(photoId, bitmap =>
            {
                thumbnail = bitmap;
                done.Set();
            }, message =>
            {
                error = message;
                done.Set();
            });
            bool finished = StaPump.PumpUntil(dispatcher, () => done.IsSet, TimeSpan.FromSeconds(20));
            Assert.True(finished, $"la miniatura no llegó; error: {error ?? "ninguno"}");
            crop = loader.GetFaceCrop(faceId);
        }, TimeSpan.FromSeconds(30));

        Assert.NotNull(thumbnail);
        Assert.Null(session.Thumbs.Get(photoId, mtime));
        Assert.NotNull(crop);
        Assert.Null(session.FaceCrops.Get(faceId));
    }

    [Fact]
    public async Task GetFaceCrop_SecondCall_ReturnsTheCachedInstance()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long faceId = InsertFace(session, session.Db.Catalog.GetPhotos().Single().Id);
        using var loader = new ThumbnailLoader(session);
        Assert.Null(loader.TryGetCachedFaceCrop(faceId));

        BitmapSource? first = loader.GetFaceCrop(faceId);

        Assert.NotNull(first);
        Assert.Same(first, loader.TryGetCachedFaceCrop(faceId));
        Assert.Same(first, loader.GetFaceCrop(faceId));
    }

    [Fact]
    public async Task PrefetchFaceCrops_CachesStoredCropsAndDoesNotGenerateMissingOnes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;
        long stored = InsertFace(session, photoId);
        long unstored = InsertFace(session, photoId);
        session.FaceCrops.Put(stored, SyntheticJpeg.Encode(30, 30));
        using var loader = new ThumbnailLoader(session);

        await loader.PrefetchFaceCropsAsync(new[] { stored, unstored, 987654L }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        BitmapSource? cached = loader.TryGetCachedFaceCrop(stored);
        Assert.NotNull(cached);
        Assert.True(cached!.IsFrozen);
        Assert.Null(loader.TryGetCachedFaceCrop(unstored));
        Assert.Null(loader.TryGetCachedFaceCrop(987654L));
        Assert.Null(session.FaceCrops.Get(unstored));
    }

    [Fact]
    public async Task PrefetchFaceCrops_WithMoreThanOneBatch_CachesAllStoredCrops()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;
        long[] faces = Enumerable.Range(0, 120).Select(_ => InsertFace(session, photoId)).ToArray();
        byte[] jpeg = SyntheticJpeg.Encode(16, 16);
        foreach (long face in faces)
            session.FaceCrops.Put(face, jpeg);
        using var loader = new ThumbnailLoader(session);

        await loader.PrefetchFaceCropsAsync(faces, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.All(faces, face => Assert.NotNull(loader.TryGetCachedFaceCrop(face)));
    }

    [Fact]
    public async Task PrefetchFaceCrops_WhenCancelled_CachesNothingAndDoesNotThrow()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long face = InsertFace(session, session.Db.Catalog.GetPhotos().Single().Id);
        session.FaceCrops.Put(face, SyntheticJpeg.Encode(16, 16));
        using var loader = new ThumbnailLoader(session);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await loader.PrefetchFaceCropsAsync(new[] { face }, cts.Token).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(loader.TryGetCachedFaceCrop(face));
    }

    [Fact]
    public void DecodeLongSideForPortrait_UsesTheCropAndDpiInsteadOfTheWholePhoto()
    {
        var crop = new CoverCrop(0.25, 0.25, 0.1875, 1.0 / 3.0);

        int one = ThumbnailLoader.DecodeLongSideForPortrait(4000, 3000, crop, 1);
        int two = ThumbnailLoader.DecodeLongSideForPortrait(4000, 3000, crop, 2);

        Assert.Equal(768, one);
        Assert.Equal(1536, two);
        Assert.True(one < 4000);
        Assert.Equal(4000, ThumbnailLoader.DecodeLongSideForPortrait(4000, 3000,
            new CoverCrop(0.4, 0.4, 0.02, 0.02), 1));
    }

    [Fact]
    public async Task GetPortrait_WithSavedCrop_StoresItInFacesDbForTheNextLoader()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg", 1000, 1000);
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long face = InsertFace(session, session.Db.Catalog.GetPhotos().Single().Id);
        var crop = new CoverCrop(0.1, 0.1, 0.3, 0.4);

        using (var first = new ThumbnailLoader(session))
        {
            BitmapSource? portrait = first.GetPortrait(face, crop);

            Assert.NotNull(portrait);
            Assert.Equal(144, portrait!.PixelWidth);
            Assert.Equal(192, portrait.PixelHeight);
            Assert.Equal(96, portrait.DpiX, 3);
        }

        File.Delete(tmp.PathOf("A/1.jpg"));
        using var second = new ThumbnailLoader(session);
        BitmapSource? stored = second.GetPortrait(face, crop);

        Assert.NotNull(stored);
        Assert.Equal(144, stored!.PixelWidth);
        Assert.Equal(192, stored.PixelHeight);
    }

    [Fact]
    public async Task GetPortrait_AtHighDpi_GeneratesMorePhysicalPixelsForTheSameLogicalSize()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg", 1000, 1000);
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long face = InsertFace(session, session.Db.Catalog.GetPhotos().Single().Id);
        using var loader = new ThumbnailLoader(session) { PixelsPerDip = 2 };

        BitmapSource? portrait = loader.GetPortrait(face, new CoverCrop(0.1, 0.1, 0.3, 0.4));

        Assert.NotNull(portrait);
        Assert.Equal(288, portrait!.PixelWidth);
        Assert.Equal(384, portrait.PixelHeight);
        Assert.Equal(192, portrait.DpiX, 3);
    }

    [Fact]
    public async Task PrefetchPortraits_LoadsStoredPortraitsIntoMemory()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg", 1000, 1000);
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long face = InsertFace(session, session.Db.Catalog.GetPhotos().Single().Id);
        var crop = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        using (var first = new ThumbnailLoader(session))
            Assert.NotNull(first.GetPortrait(face, crop));

        using var second = new ThumbnailLoader(session);
        Assert.Null(second.TryGetCachedPortrait(face, crop));

        await second.PrefetchPortraitsAsync(
                new[] { new ThumbnailLoader.PortraitRef(face, crop) }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotNull(second.TryGetCachedPortrait(face, crop));
    }

    [Fact]
    public async Task PrefetchThumbnails_CachesStoredCurrentThumbnailsOnly()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        Photo[] photos = session.Db.Catalog.GetPhotos().ToArray();
        session.Thumbs.Put(photos[0].Id, SyntheticJpeg.Encode(20, 20), photos[0].MtimeUtc);
        session.Thumbs.Put(photos[1].Id, SyntheticJpeg.Encode(20, 20), photos[1].MtimeUtc + 1);
        using var loader = new ThumbnailLoader(session);

        loader.PrefetchThumbnails(photos.Select(photo => photo.Id).ToArray(), CancellationToken.None);

        Assert.NotNull(loader.TryGetCached(photos[0].Id));
        Assert.Null(loader.TryGetCached(photos[1].Id));
    }

    private static long InsertFace(CollectionSession session, long photoId) =>
        session.Db.Catalog.InsertFace(new NewFace(photoId,
            new NormRect(0.1, 0.1, 0.4, 0.4), null, FaceState.Unconfirmed, FaceSource.Detector, 0.9));
}
