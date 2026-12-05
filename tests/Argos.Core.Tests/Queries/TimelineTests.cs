using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class TimelineTests
{
    [Fact]
    public void YearsCountsPerYearAndUndatedCountsTheRest()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Queries.AddPhoto(db, "1985.00.00 Verano/a.jpg");
        Queries.AddPhoto(db, "1985.00.00 Verano/b.jpg");
        Queries.AddPhoto(db, "A/c.jpg", taken: "1986-05-05T10:00:00");
        Queries.AddPhoto(db, "A/d.jpg", taken: "1990-01-01T00:00:00");
        Queries.AddPhoto(db, "Varios/e.jpg");

        var timeline = new Timeline(db);

        Assert.Equal(new[]
        {
            new YearBucket(1985, 2),
            new YearBucket(1986, 1),
            new YearBucket(1990, 1),
        }, timeline.Years());
        Assert.Equal(1, timeline.Undated());
    }

    [Fact]
    public void PhotosByMonthUsesExifThenFolderAndZeroMonthMeansYearOnly()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Queries.AddPhoto(db, "1985.00.00 Verano/a.jpg");                     // carpeta sin mes
        Queries.AddPhoto(db, "1987.08.11 Playa/b.jpg");                      // carpeta con mes
        Queries.AddPhoto(db, "A/c.jpg", taken: "1986-05-05T10:00:00");       // EXIF manda
        Queries.AddPhoto(db, "1986.01.01 Carpeta/d.jpg", taken: "1990-11-30T00:00:00");
        Queries.AddPhoto(db, "Varios/e.jpg");                                // sin fecha: fuera

        var timeline = new Timeline(db);

        IReadOnlyList<PhotoMonth> months = timeline.PhotosByMonth();
        Assert.Equal(new[] { (1985, 0), (1986, 5), (1987, 8), (1990, 11), (0, 0) },
            months.Select(item => (item.Year, item.Month)));
        Assert.Equal(5, months.Count);
    }

    [Fact]
    public void PhotosByMonth_YearOnlyExif_GivesMonthZeroEvenWithDatedFolder()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        // EXIF 1 de enero a las 00:00:00 = solo se sabe el año (tarea 35): mes 0, sin recurrir a la carpeta.
        Queries.AddPhoto(db, "1985.08.11 Playa/a.jpg", taken: "1978-01-01T00:00:00");

        var timeline = new Timeline(db);

        PhotoMonth month = Assert.Single(timeline.PhotosByMonth());
        Assert.Equal((1978, 0), (month.Year, month.Month));
    }

    [Fact]
    public void WithinNarrowsYearsAndUndated()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Queries.AddPhoto(db, "A/1.jpg", taken: "1985-01-01T00:00:00", rating: 5);
        Queries.AddPhoto(db, "A/2.jpg", taken: "1986-01-01T00:00:00", rating: 1);
        Queries.AddPhoto(db, "A/3.jpg", rating: 5);

        var timeline = new Timeline(db);
        var within = new PhotoFilter { MinRating = 5 };

        Assert.Equal(new[] { new YearBucket(1985, 1) }, timeline.Years(within));
        Assert.Equal(1, timeline.Undated(within));
    }
}
