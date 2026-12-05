using System.IO;
using Argos.App.Common;
using Xunit;

namespace Argos.App.Tests.Common;

public class LocalCacheTests
{
    private const string CollectionPath = @"C:\Fotos\Familia";

    [Fact]
    public void HomePreview_WrittenThenRead_ReturnsTheSame()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        byte[][] covers = { new byte[] { 1, 2, 3 }, new byte[] { 4, 5 } };

        cache.WriteHomePreview(CollectionPath, new HomePreview(13620, covers));
        HomePreview? read = cache.ReadHomePreview(CollectionPath);

        Assert.NotNull(read);
        Assert.Equal(13620, read!.PhotoCount);
        Assert.Equal(2, read.CoverJpegs.Count);
        Assert.Equal(covers[0], read.CoverJpegs[0]);
        Assert.Equal(covers[1], read.CoverJpegs[1]);
    }

    [Fact]
    public void HomePreview_WithoutCountAndFewerCovers_DropsStaleCoverFiles()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        cache.WriteHomePreview(CollectionPath, new HomePreview(5, new[] { new byte[] { 1 }, new byte[] { 2 } }));

        cache.WriteHomePreview(CollectionPath, new HomePreview(null, new[] { new byte[] { 9 } }));
        HomePreview? read = cache.ReadHomePreview(CollectionPath);

        Assert.NotNull(read);
        Assert.Null(read!.PhotoCount);
        Assert.Single(read.CoverJpegs);
        Assert.Equal(new byte[] { 9 }, read.CoverJpegs[0]);
    }

    [Fact]
    public void Landing_WrittenThenRead_ReturnsTheSame()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);

        cache.WriteLanding(CollectionPath, new LandingSnapshot(new long[] { 7, 3, 9 }, 3));
        LandingSnapshot? read = cache.ReadLanding(CollectionPath);

        Assert.NotNull(read);
        Assert.Equal(new long[] { 7, 3, 9 }, read!.GridPhotoIds);
        Assert.Equal(3, read.PreviewPhotoId);
    }

    [Fact]
    public void Landing_WithoutPreview_KeepsPreviewNull()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);

        cache.WriteLanding(CollectionPath, new LandingSnapshot(new long[] { 1 }, null));

        Assert.Null(cache.ReadLanding(CollectionPath)!.PreviewPhotoId);
    }

    [Fact]
    public void Landing_WithMoreThanTheLimit_KeepsTheFirstOnes()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        long[] many = Enumerable.Range(1, LocalCache.LandingGridLimit + 50).Select(i => (long)i).ToArray();

        cache.WriteLanding(CollectionPath, new LandingSnapshot(many, null));
        LandingSnapshot? read = cache.ReadLanding(CollectionPath);

        Assert.Equal(LocalCache.LandingGridLimit, read!.GridPhotoIds.Count);
        Assert.Equal(many.Take(LocalCache.LandingGridLimit), read.GridPhotoIds);
    }

    [Fact]
    public void Read_WhenNothingWasWritten_ReturnsNull()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);

        Assert.Null(cache.ReadHomePreview(CollectionPath));
        Assert.Null(cache.ReadLanding(CollectionPath));
    }

    [Fact]
    public void Read_WithCorruptJson_ReturnsNullWithoutThrowing()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        cache.WriteHomePreview(CollectionPath, new HomePreview(1, Array.Empty<byte[]>()));
        cache.WriteLanding(CollectionPath, new LandingSnapshot(new long[] { 1 }, null));
        string dir = Directory.GetDirectories(root.Path).Single();
        File.WriteAllText(Path.Combine(dir, "home.json"), "{ esto no es json");
        File.WriteAllText(Path.Combine(dir, "landing.json"), "{\"grid\": [1, 2");

        Assert.Null(cache.ReadHomePreview(CollectionPath));
        Assert.Null(cache.ReadLanding(CollectionPath));
    }

    [Fact]
    public void ReadHomePreview_WithMissingCoverFile_ReturnsNull()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        cache.WriteHomePreview(CollectionPath, new HomePreview(2, new[] { new byte[] { 1 }, new byte[] { 2 } }));
        string dir = Directory.GetDirectories(root.Path).Single();
        File.Delete(Path.Combine(dir, "cover-1.jpg"));

        Assert.Null(cache.ReadHomePreview(CollectionPath));
    }

    [Fact]
    public void ReadLanding_WithoutGridField_ReturnsNull()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        cache.WriteLanding(CollectionPath, new LandingSnapshot(new long[] { 1 }, null));
        string dir = Directory.GetDirectories(root.Path).Single();
        File.WriteAllText(Path.Combine(dir, "landing.json"), "{\"preview\": 4}");

        Assert.Null(cache.ReadLanding(CollectionPath));
    }

    [Fact]
    public void Write_LeavesNoTemporaryFiles()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);

        cache.WriteHomePreview(CollectionPath, new HomePreview(1, new[] { new byte[] { 1 } }));
        cache.WriteLanding(CollectionPath, new LandingSnapshot(new long[] { 1 }, 1));

        Assert.Empty(Directory.GetFiles(root.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Key_IsTheSameForOtherCasing_AndDifferentForOtherPaths()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        cache.WriteLanding(@"C:\Fotos\Familia", new LandingSnapshot(new long[] { 1 }, null));

        Assert.NotNull(cache.ReadLanding(@"c:\FOTOS\familia"));
        Assert.NotNull(cache.ReadLanding(@"C:\Fotos\Familia\"));
        Assert.Null(cache.ReadLanding(@"C:\Fotos\Otra"));
        Assert.Single(Directory.GetDirectories(root.Path));
        Assert.Equal(16, Path.GetFileName(Directory.GetDirectories(root.Path).Single()).Length);
    }

    [Fact]
    public void Constructor_WithEmptyRoot_Throws()
    {
        Assert.Throws<ArgumentException>(() => new LocalCache(" "));
    }

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "argos-localcache-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
