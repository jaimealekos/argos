using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogCountPhotosTests
{
    [Fact]
    public void CountPhotos_MatchesGetPhotosCount_WithPresentAndMissingPhotos()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long folderId = db.Catalog.EnsureFolder("A");
        long present = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long missing = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/b.jpg"));
        db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/c.jpg"));
        db.Catalog.SetMissing(missing, true);

        Assert.NotEqual(present, missing);
        Assert.Equal(3, db.Catalog.CountPhotos());
        Assert.Equal(db.Catalog.GetPhotos().Count, db.Catalog.CountPhotos());
    }

    [Fact]
    public void CountPhotos_OnEmptyCatalog_IsZero()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        Assert.Equal(0, db.Catalog.CountPhotos());
        Assert.Empty(db.Catalog.GetPhotos());
    }
}
