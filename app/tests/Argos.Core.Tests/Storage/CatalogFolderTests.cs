using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogFolderTests
{
    [Fact]
    public void EnsureFolderCreatesParentsAndReusesIds()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long idAbc = db.Catalog.EnsureFolder("A/B/C");
        long idAb = db.Catalog.EnsureFolder("A/B");
        long idAbcAgain = db.Catalog.EnsureFolder("A/B/C");

        Assert.NotEqual(idAb, idAbc);
        Assert.Equal(idAbc, idAbcAgain);

        var folderA = db.Catalog.GetFolder("A");
        var folderAb = db.Catalog.GetFolder("A/B");
        var folderAbc = db.Catalog.GetFolder("A/B/C");

        Assert.NotNull(folderA);
        Assert.NotNull(folderAb);
        Assert.NotNull(folderAbc);
        Assert.Equal(folderA!.Id, folderAb!.ParentId);
        Assert.Equal(folderAb.Id, folderAbc!.ParentId);
        Assert.Equal("C", folderAbc.Name);
    }

    [Fact]
    public void EnsureFolderRootIsIdempotentAndParentsNestedPaths()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long root = db.Catalog.EnsureFolder("");
        long rootAgain = db.Catalog.EnsureFolder("");

        Assert.Equal(root, rootAgain);
        Assert.NotNull(db.Catalog.GetFolder(""));

        long folderA = db.Catalog.EnsureFolder("A");
        long folderAAgain = db.Catalog.EnsureFolder("A");

        Assert.Equal(folderA, folderAAgain);

        db.Catalog.EnsureFolder("A/B");
        Assert.Equal(folderA, db.Catalog.GetFolder("A/B")!.ParentId);
        Assert.Equal("A", db.Catalog.GetFolder("A")!.Name);
    }

    [Fact]
    public void EffectiveCoverUsesFirstNaturalPhotoOrChosen()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoB = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/b.jpg"));
        long photoA = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));

        Assert.Equal(photoA, db.Catalog.GetEffectiveCover(folderId));

        db.Catalog.SetFolderCover(folderId, photoB);
        Assert.Equal(photoB, db.Catalog.GetEffectiveCover(folderId));

        db.Catalog.SetFolderCover(folderId, null);
        Assert.Equal(photoA, db.Catalog.GetEffectiveCover(folderId));
    }

    [Fact]
    public void EffectiveCoverFallsBackToSubfolders()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long parentId = db.Catalog.EnsureFolder("A");
        long subFolderId = db.Catalog.EnsureFolder("A/Sub");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(subFolderId, "A/Sub/c.jpg"));

        Assert.Equal(photoId, db.Catalog.GetEffectiveCover(parentId));
    }

    [Fact]
    public void EffectiveCoverSkipsMissingPhotos()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long missing = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long present = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/b.jpg"));
        db.Catalog.SetMissing(missing, true);

        Assert.Equal(present, db.Catalog.GetEffectiveCover(folderId));
    }

    [Fact]
    public void CountPhotosPerFolderIgnoresMissingAndSubfolders()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long present = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long missing = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/b.jpg"));
        db.Catalog.SetMissing(missing, true);

        var counts = db.Catalog.CountPhotosPerFolder();
        Assert.True(counts.TryGetValue(folderId, out int count));
        Assert.Equal(1, count);
        Assert.NotNull(db.Catalog.GetPhoto(present));
    }

    [Fact]
    public void GetPhotosInFolderRecursiveIncludesSubfolders()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long parentId = db.Catalog.EnsureFolder("A");
        long subFolderId = db.Catalog.EnsureFolder("A/Sub");
        db.Catalog.InsertPhoto(Samples.Photo(parentId, "A/a.jpg"));
        db.Catalog.InsertPhoto(Samples.Photo(subFolderId, "A/Sub/b.jpg"));

        Assert.Single(db.Catalog.GetPhotosInFolder(parentId, recursive: false));
        Assert.Equal(2, db.Catalog.GetPhotosInFolder(parentId, recursive: true).Count);
    }
}
