using System;
using System.Linq;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogMiscTests
{
    [Fact]
    public void RatingAndRotationOutOfRangeThrow()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));

        Assert.Throws<ArgumentOutOfRangeException>(() => db.Catalog.SetRating(new[] { photoId }, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.Catalog.SetUserRotation(new[] { photoId }, 45));
    }

    [Fact]
    public void FaceQueryFiltersByStateAndPerson()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long confirmed = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));
        db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, null));

        Assert.Equal(2, db.Catalog.GetFaces(new FaceQuery()).Count);
        Assert.Single(db.Catalog.GetFaces(new FaceQuery(State: FaceState.Confirmed)));
        Assert.Single(db.Catalog.GetFaces(new FaceQuery(PersonId: personId)));
        Assert.Single(db.Catalog.GetFaces(new FaceQuery(HasPerson: false)));
        Assert.Equal(confirmed, db.Catalog.GetFaces(new FaceQuery(PhotoIds: new[] { photoId }, HasPerson: true)).Single().Id);
    }

    [Fact]
    public void FaceQueryWithEmptyPhotoIdsReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, null));

        Assert.Empty(db.Catalog.GetFaces(new FaceQuery(PhotoIds: Array.Empty<long>())));
    }

    [Fact]
    public void PlacesCreateHierarchyAndReturnPath()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long placeId = db.Catalog.EnsurePlace(new[] { "España", "Madrid", "Casa" });
        long sameId = db.Catalog.EnsurePlace(new[] { "España", "Madrid", "Casa" });

        Assert.Equal(placeId, sameId);
        Assert.Equal("España › Madrid › Casa", db.Catalog.PlacePath(placeId));
        Assert.Equal(3, db.Catalog.GetPlaces().Count);
    }

    [Fact]
    public void PlacePathWithUnknownPlaceThrows()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        Assert.Throws<InvalidOperationException>(() => db.Catalog.PlacePath(999));
    }

    [Fact]
    public void RecordingsAddedAndDeletedWithUndo()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));

        long recordingId = db.Catalog.AddRecording(photoId, "voz.m4a", 1000);
        Assert.Single(db.Catalog.GetRecordings(photoId));

        db.Catalog.DeleteRecording(recordingId);
        Assert.Empty(db.Catalog.GetRecordings(photoId));

        db.Undo.Undo();
        Assert.Single(db.Catalog.GetRecordings(photoId));
    }

    [Fact]
    public void AnalysisOnlyCountsWithCurrentHash()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        string currentHash = db.Catalog.GetPhoto(photoId)!.ContentHash;

        db.Catalog.MarkAnalyzed(photoId, "faces", "modelo", currentHash);
        Assert.True(db.Catalog.IsAnalyzed(photoId, "faces", "modelo", currentHash));
        Assert.False(db.Catalog.IsAnalyzed(photoId, "faces", "modelo", "otro-hash"));
        Assert.Contains(photoId, db.Catalog.AnalyzedPhotoIds("faces", "modelo"));

        db.Catalog.MarkAnalyzed(photoId, "faces", "modelo", "hash-viejo");
        Assert.DoesNotContain(photoId, db.Catalog.AnalyzedPhotoIds("faces", "modelo"));
    }

    [Fact]
    public void SavedFiltersOverwrittenByName()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long firstId = db.Catalog.SaveFilter("Favoritas", "{\"rating\":5}");
        long secondId = db.Catalog.SaveFilter("Favoritas", "{\"rating\":4}");

        Assert.Equal(firstId, secondId);
        var filters = db.Catalog.GetSavedFilters();
        Assert.Single(filters);
        Assert.Equal("{\"rating\":4}", filters[0].Json);

        db.Catalog.DeleteSavedFilter(firstId);
        Assert.Empty(db.Catalog.GetSavedFilters());
    }

    [Fact]
    public void CollectionSettingsHaveDefault()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        Assert.Equal(string.Empty, db.Catalog.GetSetting("ignored_folder_names"));
        db.Catalog.SetSetting("clave", "valor");
        Assert.Equal("valor", db.Catalog.GetSetting("clave"));
    }

    [Fact]
    public void DeletePhotoRemovesFacesAndRecordings()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, null));
        db.Catalog.AddRecording(photoId, "voz.m4a", 1000);

        db.Catalog.DeletePhoto(photoId);

        Assert.Null(db.Catalog.GetPhoto(photoId));
        Assert.Empty(db.Catalog.GetFacesForPhoto(photoId));
        Assert.Empty(db.Catalog.GetRecordings(photoId));
        Assert.Empty(db.Catalog.GetFaces(new FaceQuery(PhotoIds: new[] { photoId })));
    }

    [Fact]
    public void DeletePhotoClearsFolderCover()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        db.Catalog.SetFolderCover(folderId, photoId);
        Assert.Equal(photoId, db.Catalog.GetFolder("A")!.CoverPhotoId);

        db.Catalog.DeletePhoto(photoId);

        Assert.Null(db.Catalog.GetFolder("A")!.CoverPhotoId);
    }
}
