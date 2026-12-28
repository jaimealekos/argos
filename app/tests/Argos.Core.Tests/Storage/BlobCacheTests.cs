using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class BlobCacheTests
{
    [Fact]
    public void ThumbsRespectStamp()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenThumbs(tmp.Root, JournalMode.Delete);

        byte[] data = { 1, 2, 3 };
        cache.Put(7, data, stamp: 100);

        Assert.Equal(data, cache.Get(7, expectedStamp: 100));
        Assert.Null(cache.Get(7, expectedStamp: 200));
        Assert.Null(cache.Get(8));

        cache.Delete(7);
        Assert.Null(cache.Get(7));
    }

    [Fact]
    public void FaceCropsStoreAndRetrieve()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenFaceCrops(tmp.Root, JournalMode.Delete);

        byte[] data = { 9, 8, 7 };
        cache.Put(3, data);

        Assert.Equal(data, cache.Get(3));
        Assert.Null(cache.Get(4));
    }

    [Fact]
    public void GetThumbsReturnsOnlyPresentStoredBlobs()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenThumbs(tmp.Root, JournalMode.Delete);

        cache.Put(1, new byte[] { 1 }, stamp: 10);
        cache.Put(2, new byte[] { 2 }, stamp: 20);
        cache.Put(3, new byte[] { 3 }, stamp: 30);

        IReadOnlyDictionary<long, (long MtimeUtc, byte[] Jpeg)> found = cache.GetThumbs(new long[] { 1, 2, 3, 99 });

        Assert.Equal(3, found.Count);
        Assert.Equal(10, found[1].MtimeUtc);
        Assert.Equal(new byte[] { 1 }, found[1].Jpeg);
        Assert.Equal(20, found[2].MtimeUtc);
        Assert.False(found.ContainsKey(99));
    }

    [Fact]
    public void GetThumbsWithNoIdsReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenThumbs(tmp.Root, JournalMode.Delete);

        Assert.Empty(cache.GetThumbs(Array.Empty<long>()));
    }

    [Fact]
    public void PutThumbsStoresSeveralInOneBatch()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenThumbs(tmp.Root, JournalMode.Delete);

        cache.PutThumbs(new (long, long, byte[])[]
        {
            (5, 50, new byte[] { 5 }),
            (6, 60, new byte[] { 6 }),
        });

        Assert.Equal(new byte[] { 5 }, cache.Get(5, expectedStamp: 50));
        Assert.Equal(new byte[] { 6 }, cache.Get(6, expectedStamp: 60));
    }

    [Fact]
    public void GetThumbsOnFaceCropsThrows()
    {
        using var tmp = new TempDir();
        using var cache = BlobCache.OpenFaceCrops(tmp.Root, JournalMode.Delete);

        Assert.Throws<InvalidOperationException>(() => cache.GetThumbs(new long[] { 1 }));
    }
}
