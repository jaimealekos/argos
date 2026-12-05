using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class PeopleStatsTests
{
    [Fact]
    public void AllOrdersByPhotoCountAndResolvesCoverFace()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long ana = db.Catalog.CreatePerson("Ana");
        long luis = db.Catalog.CreatePerson("Luis");
        db.Catalog.CreatePerson("Sin fotos");
        long first = Queries.AddPhoto(db, "A/1.jpg");
        long second = Queries.AddPhoto(db, "A/2.jpg");
        long anaFace = Queries.AddFace(db, first, ana, FaceState.Confirmed);
        Queries.AddFace(db, second, ana, FaceState.Confirmed);
        Queries.AddFace(db, second, luis, FaceState.Confirmed);

        var stats = new PeopleStats(db);
        var summaries = stats.All();

        Assert.Equal(3, summaries.Count);
        Assert.Equal("Ana", summaries[0].Name);
        Assert.Equal(2, summaries[0].PhotoCount);
        Assert.Equal(anaFace, summaries[0].CoverFaceId);
        Assert.Equal("Luis", summaries[1].Name);
        Assert.Equal(1, summaries[1].PhotoCount);
        Assert.Equal("Sin fotos", summaries[2].Name);
        Assert.Equal(0, summaries[2].PhotoCount);
    }

    [Fact]
    public void AppearsWithCountsSharedPhotosAndHonoursTop()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long ana = db.Catalog.CreatePerson("Ana");
        long luis = db.Catalog.CreatePerson("Luis");
        long pedro = db.Catalog.CreatePerson("Pedro");
        long first = Queries.AddPhoto(db, "A/1.jpg");
        long second = Queries.AddPhoto(db, "A/2.jpg");
        long third = Queries.AddPhoto(db, "A/3.jpg");
        Queries.AddFace(db, first, ana, FaceState.Confirmed);
        Queries.AddFace(db, first, luis, FaceState.Confirmed);
        Queries.AddFace(db, second, ana, FaceState.Confirmed);
        Queries.AddFace(db, second, luis, FaceState.Confirmed);
        Queries.AddFace(db, third, ana, FaceState.Confirmed);
        Queries.AddFace(db, third, pedro, FaceState.Confirmed);

        var stats = new PeopleStats(db);
        var coPeople = stats.AppearsWith(ana);

        Assert.Equal(new[] { new CoPerson(luis, "Luis", 2), new CoPerson(pedro, "Pedro", 1) }, coPeople);
        Assert.Equal(new[] { new CoPerson(luis, "Luis", 2) }, stats.AppearsWith(ana, top: 1));
    }

    [Fact]
    public void YearsOfListsYearsWithPhotos()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long ana = db.Catalog.CreatePerson("Ana");
        long folderDated = Queries.AddPhoto(db, "1985.00.00 Verano/a.jpg");
        long taken = Queries.AddPhoto(db, "A/b.jpg", taken: "1986-05-05T10:00:00");
        Queries.AddFace(db, folderDated, ana, FaceState.Confirmed);
        Queries.AddFace(db, taken, ana, FaceState.Confirmed);

        var stats = new PeopleStats(db);

        Assert.Equal(new[] { new YearBucket(1985, 1), new YearBucket(1986, 1) }, stats.YearsOf(ana));
    }

    [Fact]
    public void UnnamedFaceCountIgnoresConfirmedAndIgnored()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long ana = db.Catalog.CreatePerson("Ana");
        long photo = Queries.AddPhoto(db, "A/1.jpg");
        Queries.AddFace(db, photo, null, FaceState.Unconfirmed);
        Queries.AddFace(db, photo, null, FaceState.Unconfirmed);
        Queries.AddFace(db, photo, null, FaceState.Ignored);
        Queries.AddFace(db, photo, ana, FaceState.Confirmed);

        Assert.Equal(2, new PeopleStats(db).UnnamedFaceCount());
    }
}
