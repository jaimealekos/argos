using System;
using System.Linq;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class PhotoQueryTests
{
    [Fact]
    public void MultipleFoldersReturnUnionWithoutDuplicates()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long parent = Queries.AddPhoto(db, "Caja/1.jpg");
        long child = Queries.AddPhoto(db, "Caja/Sub/2.jpg");
        long other = Queries.AddPhoto(db, "Otra/3.jpg");
        long outside = Queries.AddPhoto(db, "Fuera/4.jpg");

        var query = new PhotoQuery(db);

        // Una carpeta seleccionada que contiene a otra no duplica sus fotos (el OR no repite filas).
        IReadOnlyList<long> union = query.Run(new PhotoFilter
        {
            FolderRelPaths = new[] { "Caja", "Caja/Sub", "Otra" },
            IncludeSubfolders = true,
        }, PhotoSort.FolderThenName);

        Assert.Equal(new[] { parent, child, other }, union);
        Assert.Equal(union.Count, union.Distinct().Count());
        Assert.DoesNotContain(outside, union);

        Assert.Equal(new[] { parent, other }, query.Run(new PhotoFilter
        {
            FolderRelPaths = new[] { "Caja", "Otra" },
            IncludeSubfolders = false,
        }, PhotoSort.FolderThenName));
    }

    [Fact]
    public void RollFoldersIncludeSubfoldersAndCombineWithYear()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long first = Queries.AddPhoto(db, "RollA/1.jpg", taken: "1978-05-25T00:00:00");
        long inSubfolder = Queries.AddPhoto(db, "RollA/raw/2.jpg", taken: "1978-06-01T00:00:00");
        long second = Queries.AddPhoto(db, "RollB/3.jpg", taken: "1978-07-02T00:00:00");
        long otherYear = Queries.AddPhoto(db, "RollA/4.jpg", taken: "1990-01-01T00:00:00");
        long outside = Queries.AddPhoto(db, "Caja/5.jpg", taken: "1978-05-25T00:00:00");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter
        {
            RollFolders = new[] { "RollA", "RollB" },
            // Las subcarpetas de un carrete van siempre, aunque el filtro lo desactive.
            IncludeSubfolders = false,
            YearFrom = 1978,
            YearTo = 1978,
        }, PhotoSort.FolderThenName);

        Assert.Equal(new[] { first, inSubfolder, second }, result);
        Assert.DoesNotContain(otherYear, result);
        Assert.DoesNotContain(outside, result);
        Assert.Equal(3, query.Count(new PhotoFilter { RollFolders = new[] { "RollA", "RollB" }, YearFrom = 1978, YearTo = 1978 }));
    }

    [Fact]
    public void EmptyFilterReturnsAllNonMissingInNaturalOrder()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long photoA2 = Queries.AddPhoto(db, "A/a2.jpg");
        long photoA10 = Queries.AddPhoto(db, "A/a10.jpg");
        long photoA1 = Queries.AddPhoto(db, "A/a1.jpg");
        long photoB = Queries.AddPhoto(db, "B/b.jpg");
        long missing = Queries.AddPhoto(db, "A/z-ausente.jpg");
        db.Catalog.SetMissing(missing, true);

        var query = new PhotoQuery(db);

        Assert.Equal(new[] { photoA1, photoA2, photoA10, photoB }, query.Run(new PhotoFilter(), PhotoSort.FolderThenName));
        Assert.Equal(4, query.Count(new PhotoFilter()));
        Assert.Equal(5, query.Count(new PhotoFilter { IncludeMissing = true }));
    }

    [Fact]
    public void PeopleAllAndAnyOnlyCountConfirmedFaces()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long ana = db.Catalog.CreatePerson("Ana");
        long luis = db.Catalog.CreatePerson("Luis");
        long shared = Queries.AddPhoto(db, "A/1.jpg");
        long both = Queries.AddPhoto(db, "A/2.jpg");
        long onlyLuis = Queries.AddPhoto(db, "A/3.jpg");
        long unconfirmedAna = Queries.AddPhoto(db, "A/4.jpg");
        Queries.AddFace(db, shared, ana, FaceState.Confirmed);
        Queries.AddFace(db, both, ana, FaceState.Confirmed);
        Queries.AddFace(db, both, luis, FaceState.Confirmed);
        Queries.AddFace(db, onlyLuis, luis, FaceState.Confirmed);
        Queries.AddFace(db, unconfirmedAna, ana, FaceState.Unconfirmed);

        var query = new PhotoQuery(db);

        Assert.Equal(new[] { both }, query.Run(
            new PhotoFilter { PersonIds = new[] { ana, luis }, PeopleMode = PeopleMode.All }, PhotoSort.FolderThenName));
        Assert.Equal(new[] { shared, both, onlyLuis }, query.Run(
            new PhotoFilter { PersonIds = new[] { ana, luis }, PeopleMode = PeopleMode.Any }, PhotoSort.FolderThenName));
    }

    [Fact]
    public void RatingPickAndColorCombine()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long blue = Queries.AddPhoto(db, "A/blue.jpg", rating: 5, pick: Pick.Accepted, color: ColorLabel.Blue);
        long red = Queries.AddPhoto(db, "A/red.jpg", rating: 3, pick: Pick.Accepted, color: ColorLabel.Red);
        Queries.AddPhoto(db, "A/low.jpg", rating: 2, pick: Pick.Accepted, color: ColorLabel.Red);
        Queries.AddPhoto(db, "A/pending.jpg", rating: 4, pick: Pick.Pending, color: ColorLabel.Red);
        Queries.AddPhoto(db, "A/green.jpg", rating: 4, pick: Pick.Accepted, color: ColorLabel.Green);

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter
        {
            MinRating = 3,
            Picks = new[] { Pick.Accepted },
            Colors = new[] { ColorLabel.Red, ColorLabel.Blue },
        }, PhotoSort.FolderThenName);

        Assert.Equal(new[] { blue, red }, result);
        Assert.Equal(3, query.Count(new PhotoFilter { MinRating = 3, Picks = new[] { Pick.Accepted } }));
    }

    [Fact]
    public void YearRangeFallsBackToFolderDateWhenTakenIsMissing()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long folderDated = Queries.AddPhoto(db, "1985.00.00 Verano/x.jpg");
        long taken1989 = Queries.AddPhoto(db, "A/y.jpg", taken: "1989-08-11T13:00:00");
        long taken1979 = Queries.AddPhoto(db, "A/z.jpg", taken: "1979-01-01T00:00:00");
        long taken1990 = Queries.AddPhoto(db, "A/w.jpg", taken: "1990-01-01T00:00:00");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter { YearFrom = 1980, YearTo = 1989 }, PhotoSort.DateAsc);

        Assert.Contains(folderDated, result);
        Assert.Contains(taken1989, result);
        Assert.DoesNotContain(taken1979, result);
        Assert.DoesNotContain(taken1990, result);
    }

    [Fact]
    public void UndatedOnlyReturnsPhotosWithoutExifNorFolderDate()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long folderDated = Queries.AddPhoto(db, "1985.00.00 Verano/x.jpg");
        long taken = Queries.AddPhoto(db, "A/y.jpg", taken: "1989-08-11T13:00:00");
        long undated = Queries.AddPhoto(db, "A/sin-fecha.jpg");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter { Undated = true }, PhotoSort.FolderThenName);

        Assert.Equal(new[] { undated }, result);
        Assert.DoesNotContain(folderDated, result);
        Assert.DoesNotContain(taken, result);
        Assert.Equal(1, query.Count(new PhotoFilter { Undated = true }));
    }

    [Fact]
    public void PlaceIncludesChildPlacesFromPhotoOrFolder()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long spain = db.Catalog.EnsurePlace(new[] { "España" });
        long madrid = db.Catalog.EnsurePlace(new[] { "España", "Madrid" });
        long folderWithPlace = db.Catalog.EnsureFolder("Viajes/Madrid");
        db.Catalog.SetFolderPlace(folderWithPlace, madrid);
        long byFolder = db.Catalog.InsertPhoto(new NewPhoto(folderWithPlace, "m.jpg", "Viajes/Madrid/m.jpg",
            100, 0, "hash-m", 10, 20, 1, null));
        long byPhoto = Queries.AddPhoto(db, "A/directa.jpg", placeId: madrid);
        long unrelated = Queries.AddPhoto(db, "A/suelta.jpg");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter { PlaceId = spain }, PhotoSort.FolderThenName);

        Assert.Contains(byFolder, result);
        Assert.Contains(byPhoto, result);
        Assert.DoesNotContain(unrelated, result);
    }

    [Fact]
    public void TextIgnoresCaseAndAccentsInNamesAndNotes()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long withNote = Queries.AddPhoto(db, "A/nota.jpg", note: "José en la playa");
        long withFileName = Queries.AddPhoto(db, "B/Verano con José.jpg");
        long withFolderNote = Queries.AddPhoto(db, "C/foto.jpg");
        db.Catalog.SetFolderNote(db.Catalog.EnsureFolder("C"), "Casa de José");
        long other = Queries.AddPhoto(db, "A/otra.jpg");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter { Text = "jose" }, PhotoSort.FolderThenName);

        Assert.Contains(withNote, result);
        Assert.Contains(withFileName, result);
        Assert.Contains(withFolderNote, result);
        Assert.DoesNotContain(other, result);
    }

    [Fact]
    public void RelevanceKeepsRestrictOrderAndCombinesWithOtherFilters()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long a = Queries.AddPhoto(db, "A/a.jpg");
        long b = Queries.AddPhoto(db, "A/b.jpg", rating: 5);
        long c = Queries.AddPhoto(db, "A/c.jpg");
        long d = Queries.AddPhoto(db, "A/d.jpg", rating: 5);

        var query = new PhotoQuery(db);

        Assert.Equal(new[] { c, b, d }, query.Run(
            new PhotoFilter { RestrictToPhotoIds = new[] { c, b, d } }, PhotoSort.Relevance));
        Assert.Equal(new[] { b, d }, query.Run(
            new PhotoFilter { RestrictToPhotoIds = new[] { c, b, d }, MinRating = 5 }, PhotoSort.Relevance));
    }

    [Fact]
    public void RestrictToEmptyListReturnsNothing()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Queries.AddPhoto(db, "A/a.jpg");

        var query = new PhotoQuery(db);
        var filter = new PhotoFilter { RestrictToPhotoIds = Array.Empty<long>() };

        Assert.Empty(query.Run(filter, PhotoSort.Relevance));
        Assert.Equal(0, query.Count(filter));
    }

    [Fact]
    public void HasNoteAndHasUnnamedFacesFilter()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long withNote = Queries.AddPhoto(db, "A/nota.jpg", note: "hola");
        long withRecording = Queries.AddPhoto(db, "A/grabacion.jpg");
        db.Catalog.AddRecording(withRecording, "voz.m4a", 1000);
        Queries.AddPhoto(db, "A/limpia.jpg");

        var query = new PhotoQuery(db);
        var notes = query.Run(new PhotoFilter { HasNote = true }, PhotoSort.FolderThenName);
        Assert.Equal(new[] { withNote }, notes);
        Assert.Equal(new[] { withRecording }, query.Run(new PhotoFilter { HasAudio = true }, PhotoSort.FolderThenName));
        Assert.Equal(2, query.Count(new PhotoFilter { HasNote = false }));

        long withFace = Queries.AddPhoto(db, "A/cara.jpg");
        Queries.AddFace(db, withFace, null, FaceState.Unconfirmed);
        Assert.Equal(new[] { withFace }, query.Run(new PhotoFilter { HasUnnamedFaces = true }, PhotoSort.FolderThenName));
    }

    [Fact]
    public void FolderFilterRespectsSubfolders()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long root = Queries.AddPhoto(db, "A/raiz.jpg");
        long sub = Queries.AddPhoto(db, "A/Sub/hija.jpg");
        Queries.AddPhoto(db, "B/otra.jpg");

        var query = new PhotoQuery(db);

        Assert.Equal(new[] { root, sub }, query.Run(new PhotoFilter { FolderRelPath = "A" }, PhotoSort.FolderThenName));
        Assert.Equal(new[] { root }, query.Run(
            new PhotoFilter { FolderRelPath = "A", IncludeSubfolders = false }, PhotoSort.FolderThenName));
    }

    [Fact]
    public void SortByDateAndRating()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long older = Queries.AddPhoto(db, "A/vieja.jpg", taken: "1980-01-01T00:00:00", rating: 1);
        long newer = Queries.AddPhoto(db, "A/nueva.jpg", taken: "2000-01-01T00:00:00", rating: 5);
        long bestRating = Queries.AddPhoto(db, "A/top.jpg", taken: "1990-01-01T00:00:00", rating: 5);

        var query = new PhotoQuery(db);

        Assert.Equal(new[] { older, bestRating, newer }, query.Run(new PhotoFilter(), PhotoSort.DateAsc));
        Assert.Equal(new[] { newer, bestRating, older }, query.Run(new PhotoFilter(), PhotoSort.DateDesc));
        Assert.Equal(new[] { newer, bestRating, older }, query.Run(new PhotoFilter(), PhotoSort.RatingDesc));
        Assert.Equal(new[] { older, newer, bestRating }, query.Run(new PhotoFilter(), PhotoSort.RatingAsc));
    }

    [Fact]
    public void SortByFolderAndNameDescendingKeepsAStableTieBreak()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long a = Queries.AddPhoto(db, "A/b.jpg");
        long a2 = Queries.AddPhoto(db, "A/c2.jpg");
        long a10 = Queries.AddPhoto(db, "A/c10.jpg");
        long aSpace = Queries.AddPhoto(db, "A B/a.jpg");
        long viaje = Queries.AddPhoto(db, "Viaje/a.jpg");
        long viaje2 = Queries.AddPhoto(db, "Viaje 2/z.jpg");

        var query = new PhotoQuery(db);
        IReadOnlyList<long> result = query.Run(new PhotoFilter(), PhotoSort.FolderThenNameDesc);

        Assert.Equal(new[] { viaje2, viaje, aSpace, a10, a2, a }, result);
    }

    [Fact]
    public void DefaultOrderIsFolderThenFileNameNatural()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long a = Queries.AddPhoto(db, "A/b.jpg");
        long c2 = Queries.AddPhoto(db, "A/c2.jpg");
        long c10 = Queries.AddPhoto(db, "A/c10.jpg");
        long aSpace = Queries.AddPhoto(db, "A B/a.jpg");
        long viaje = Queries.AddPhoto(db, "Viaje/a.jpg");
        long viaje2 = Queries.AddPhoto(db, "Viaje 2/z.jpg");

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter(), PhotoSort.FolderThenName);

        Assert.Equal(new[] { a, c2, c10, aSpace, viaje, viaje2 }, result);
    }

    [Fact]
    public void PlaceInheritsFromParentFolderToSubfolderPhoto()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long spain = db.Catalog.EnsurePlace(new[] { "España" });
        long madrid = db.Catalog.EnsurePlace(new[] { "España", "Madrid" });
        long parent = db.Catalog.EnsureFolder("Viajes");
        db.Catalog.SetFolderPlace(parent, madrid);
        long sub = db.Catalog.EnsureFolder("Viajes/2010");
        long photo = db.Catalog.InsertPhoto(new NewPhoto(sub, "x.jpg", "Viajes/2010/x.jpg", 100, 0, "hash-x", 10, 20, 1, null));

        var query = new PhotoQuery(db);
        var result = query.Run(new PhotoFilter { PlaceId = spain }, PhotoSort.FolderThenName);

        Assert.Contains(photo, result);
    }

    [Fact]
    public void TextWithQuotesIsTreatedAsData()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long withQuote = Queries.AddPhoto(db, "A/a.jpg", note: "O'Brien en la playa");
        Queries.AddPhoto(db, "A/b.jpg", note: "otra cosa");

        var query = new PhotoQuery(db);

        Assert.Empty(query.Run(new PhotoFilter { Text = "o'brien'; DROP TABLE photos;--" }, PhotoSort.FolderThenName));
        Assert.Equal(2, db.Catalog.GetPhotos().Count);
        Assert.Equal(new[] { withQuote }, query.Run(new PhotoFilter { Text = "o'brien" }, PhotoSort.FolderThenName));
    }

    [Fact]
    public void RestrictAboveParameterLimitStillWorks()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        var ids = new List<long>();
        for (int index = 0; index < 600; index++)
            ids.Add(Queries.AddPhoto(db, $"A/f{index:D4}.jpg"));

        var query = new PhotoQuery(db);
        long[] restrict = ids.OrderByDescending(id => id).ToArray();

        var result = query.Run(new PhotoFilter { RestrictToPhotoIds = restrict }, PhotoSort.Relevance);

        Assert.Equal(restrict, result);
        Assert.Equal(600, query.Count(new PhotoFilter { RestrictToPhotoIds = restrict }));
    }
}
