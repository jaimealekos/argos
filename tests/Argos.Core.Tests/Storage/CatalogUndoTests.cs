using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogUndoTests
{
    [Fact]
    public void UndoRedoRatingAndNewEditClearsRedo()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long p1 = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/1.jpg"));
        long p2 = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/2.jpg"));
        long p3 = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/3.jpg"));

        db.Catalog.SetRating(new[] { p1, p2, p3 }, 3);
        Assert.All(db.Catalog.GetPhotos(), p => Assert.Equal(3, p.Rating));

        db.Undo.Undo();
        Assert.All(db.Catalog.GetPhotos(), p => Assert.Equal(0, p.Rating));
        Assert.True(db.Undo.CanRedo);

        db.Undo.Redo();
        Assert.All(db.Catalog.GetPhotos(), p => Assert.Equal(3, p.Rating));

        db.Undo.Undo();
        Assert.True(db.Undo.CanRedo);

        db.Catalog.SetRating(new[] { p1 }, 5);
        Assert.False(db.Undo.CanRedo);
    }

    [Fact]
    public void BeginGroupBundlesSeveralEditsIntoOneStep()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long p1 = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/1.jpg"));
        long p2 = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/2.jpg"));

        using (db.Undo.BeginGroup("Etiquetar selección"))
        {
            db.Catalog.SetRating(new[] { p1, p2 }, 4);
            db.Catalog.SetColor(new[] { p1, p2 }, ColorLabel.Blue);
        }

        Assert.True(db.Undo.CanUndo);
        db.Undo.Undo();
        Assert.All(db.Catalog.GetPhotos(), p =>
        {
            Assert.Equal(0, p.Rating);
            Assert.Equal(ColorLabel.None, p.Color);
        });
        Assert.False(db.Undo.CanUndo);

        db.Undo.Redo();
        Assert.All(db.Catalog.GetPhotos(), p =>
        {
            Assert.Equal(4, p.Rating);
            Assert.Equal(ColorLabel.Blue, p.Color);
        });
    }

    [Fact]
    public void AssignFacesConfirmsAndUndoRestoresSuggestion()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Carlos");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, 0.9));
        db.Catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, 0.8) });

        db.Catalog.AssignFaces(new[] { faceId }, personId);

        var assigned = db.Catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Confirmed, assigned.State);
        Assert.Equal(personId, assigned.PersonId);
        Assert.Null(assigned.SuggestedPersonId);
        Assert.Null(assigned.SuggestedScore);

        db.Undo.Undo();

        var restored = db.Catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Unconfirmed, restored.State);
        Assert.Null(restored.PersonId);
        Assert.Equal(personId, restored.SuggestedPersonId);
        Assert.Equal(0.8, restored.SuggestedScore);
    }

    [Fact]
    public void MergePeopleMovesFacesAndUndoRestoresSameId()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long sourceId = db.Catalog.CreatePerson("Origen");
        long targetId = db.Catalog.CreatePerson("Destino");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            sourceId, FaceState.Confirmed, FaceSource.Manual, null));

        db.Catalog.MergePeople(sourceId, targetId);

        Assert.Null(db.Catalog.GetPerson(sourceId));
        Assert.NotNull(db.Catalog.GetPerson(targetId));
        Assert.Equal(targetId, db.Catalog.GetFace(faceId)!.PersonId);

        db.Undo.Undo();

        var restoredPerson = db.Catalog.GetPerson(sourceId);
        Assert.NotNull(restoredPerson);
        Assert.Equal("Origen", restoredPerson!.Name);
        Assert.Equal(sourceId, db.Catalog.GetFace(faceId)!.PersonId);
    }

    [Fact]
    public void DeletePersonUnconfirmsFacesAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));

        db.Catalog.DeletePerson(personId);

        var faceAfter = db.Catalog.GetFace(faceId)!;
        Assert.Null(faceAfter.PersonId);
        Assert.Equal(FaceState.Unconfirmed, faceAfter.State);
        Assert.Null(db.Catalog.GetPerson(personId));

        db.Undo.Undo();

        Assert.NotNull(db.Catalog.GetPerson(personId));
        var faceRestored = db.Catalog.GetFace(faceId)!;
        Assert.Equal(personId, faceRestored.PersonId);
        Assert.Equal(FaceState.Confirmed, faceRestored.State);
    }

    [Fact]
    public void DeletePersonUndoRestoresTheCoverCrop()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));
        var crop = new CoverCrop(0.1, 0.2, 0.3, 0.4);
        db.Catalog.SetPersonCover(personId, faceId, crop);

        db.Catalog.DeletePerson(personId);
        db.Undo.Undo();

        Assert.Equal(faceId, db.Catalog.GetPerson(personId)!.CoverFaceId);
        Assert.Equal(crop, db.Catalog.GetPersonCoverCrop(personId));
    }

    [Fact]
    public void MergePeopleUndoRestoresTheSourceCoverCrop()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long sourceId = db.Catalog.CreatePerson("Origen");
        long targetId = db.Catalog.CreatePerson("Destino");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            sourceId, FaceState.Confirmed, FaceSource.Manual, null));
        var crop = new CoverCrop(0.2, 0.1, 0.3, 0.4);
        db.Catalog.SetPersonCover(sourceId, faceId, crop);

        db.Catalog.MergePeople(sourceId, targetId);
        db.Undo.Undo();

        Assert.Equal(faceId, db.Catalog.GetPerson(sourceId)!.CoverFaceId);
        Assert.Equal(crop, db.Catalog.GetPersonCoverCrop(sourceId));
    }

    [Fact]
    public void UpdatePersonUndoKeepsTheCoverCrop()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));
        var crop = new CoverCrop(0.1, 0.1, 0.25, 1.0 / 3.0);
        db.Catalog.SetPersonCover(personId, faceId, crop);

        Person current = db.Catalog.GetPerson(personId)!;
        db.Catalog.UpdatePerson(current with { Note = "nota nueva" });
        db.Undo.Undo();

        Assert.Equal(crop, db.Catalog.GetPersonCoverCrop(personId));
    }

    [Fact]
    public void DeletePhotoClearsThePersonCoverFaceAndCrop()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));
        db.Catalog.SetPersonCover(personId, faceId, new CoverCrop(0.1, 0.1, 0.3, 0.4));

        db.Catalog.DeletePhoto(photoId);

        Assert.Null(db.Catalog.GetPerson(personId)!.CoverFaceId);
        Assert.Null(db.Catalog.GetPersonCoverCrop(personId));
    }

    [Fact]
    public void CreatePersonWithExistingNameThrowsDuplicateName()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        db.Catalog.CreatePerson("Ana");
        Assert.Throws<DuplicateNameException>(() => db.Catalog.CreatePerson("ana"));
    }

    [Fact]
    public void UpdatePersonWithExistingNameThrowsDuplicateName()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long anaId = db.Catalog.CreatePerson("Ana");
        long beaId = db.Catalog.CreatePerson("Bea");

        Assert.Throws<DuplicateNameException>(() =>
            db.Catalog.UpdatePerson(new Person(beaId, "Ana", null, null, null, null, null)));
        Assert.Equal("Bea", db.Catalog.GetPerson(beaId)!.Name);
        Assert.Equal("Ana", db.Catalog.GetPerson(anaId)!.Name);
    }

    [Fact]
    public void RenamePersonWithExistingNameThrowsDuplicateName()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        db.Catalog.CreatePerson("Ana");
        long otherId = db.Catalog.CreatePerson("Bea");

        Assert.Throws<DuplicateNameException>(() => db.Catalog.RenamePerson(otherId, "Ana"));
    }

    [Fact]
    public void MergePeopleUndoRestoresPreviousFaceState()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long sourceId = db.Catalog.CreatePerson("Origen");
        long targetId = db.Catalog.CreatePerson("Destino");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            sourceId, FaceState.Unconfirmed, FaceSource.Manual, null));

        db.Catalog.MergePeople(sourceId, targetId);
        Assert.Equal(targetId, db.Catalog.GetFace(faceId)!.PersonId);

        db.Undo.Undo();

        var restored = db.Catalog.GetFace(faceId)!;
        Assert.Equal(sourceId, restored.PersonId);
        Assert.Equal(FaceState.Unconfirmed, restored.State);
    }

    [Fact]
    public void DeleteFacesClearsAndUndoRestoresPersonCover()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long personId = db.Catalog.CreatePerson("Ana");
        long faceId = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            personId, FaceState.Confirmed, FaceSource.Manual, null));
        db.Catalog.SetPersonCover(personId, faceId);
        Assert.Equal(faceId, db.Catalog.GetPerson(personId)!.CoverFaceId);

        db.Catalog.DeleteFaces(new[] { faceId });
        Assert.Null(db.Catalog.GetFace(faceId));
        Assert.Null(db.Catalog.GetPerson(personId)!.CoverFaceId);

        db.Undo.Undo();

        Assert.NotNull(db.Catalog.GetFace(faceId));
        Assert.Equal(faceId, db.Catalog.GetPerson(personId)!.CoverFaceId);
    }

    [Fact]
    public void UndoStackDiscardsOldestStepsBeyondLimit()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));

        const int limit = 500;
        for (int i = 0; i < limit + 1; i++)
            db.Catalog.SetRating(new[] { photoId }, (i + 1) % 6);

        for (int i = 0; i < limit; i++)
            db.Undo.Undo();

        Assert.False(db.Undo.CanUndo);
    }
}
