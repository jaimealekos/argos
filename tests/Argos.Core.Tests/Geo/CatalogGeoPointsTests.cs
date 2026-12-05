using System;
using System.Linq;
using Argos.Core.Geo;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Tests.Metadata;
using Xunit;

namespace Argos.Core.Tests.Geo;

public class CatalogGeoPointsTests
{
    [Fact]
    public void ReadsOnlyPhotosWithCoordinatesAndRespectsTheFilter()
    {
        using var tmp = MetadataTemp.Create();
        long best = tmp.AddPhoto("A/best.jpg", taken: "2000-01-01T00:00:00");
        long other = tmp.AddPhoto("A/other.jpg", taken: "1990-01-01T00:00:00");
        long noGps = tmp.AddPhoto("A/nogps.jpg");
        long missing = tmp.AddPhoto("A/missing.jpg");

        tmp.Session.Db.Catalog.SetRating(new[] { best }, 5);
        tmp.Session.Db.Catalog.SetRating(new[] { other }, 1);
        tmp.Session.Db.Catalog.SetLocation(best, 10, 20);
        tmp.Session.Db.Catalog.SetLocation(other, -10, -20);
        tmp.Session.Db.Catalog.SetLocation(missing, 30, 40);
        tmp.Session.Db.Catalog.SetMissing(missing, true);

        var points = tmp.Session.Db.Catalog.GetGeoPoints(null);

        Assert.Equal(2, points.Count);
        Assert.DoesNotContain(points, point => point.PhotoId == noGps);
        Assert.DoesNotContain(points, point => point.PhotoId == missing);
        GeoPoint winner = Assert.Single(points, point => point.PhotoId == best);
        GeoPoint loser = Assert.Single(points, point => point.PhotoId == other);
        Assert.Equal(10, winner.Lat);
        Assert.Equal(20, winner.Lon);
        Assert.True(winner.Rank > loser.Rank);
        Assert.True(winner.Rank > int.MaxValue);

        var filtered = tmp.Session.Db.Catalog.GetGeoPoints(new PhotoFilter { MinRating = 4 });
        Assert.Equal(best, Assert.Single(filtered).PhotoId);
    }

    [Fact]
    public void PickComesBeforeDateAndDateBreaksTies()
    {
        using var tmp = MetadataTemp.Create();
        long rejected = tmp.AddPhoto("A/rejected.jpg", taken: "2020-01-01T00:00:00");
        long none = tmp.AddPhoto("A/none.jpg", taken: "2020-01-01T00:00:00");
        long pending = tmp.AddPhoto("A/pending.jpg", taken: "1990-01-01T00:00:00");
        long accepted = tmp.AddPhoto("A/accepted.jpg", taken: "1980-01-01T00:00:00");

        tmp.Session.Db.Catalog.SetRating(new[] { rejected, none, pending, accepted }, 3);
        tmp.Session.Db.Catalog.SetPick(new[] { rejected }, Pick.Rejected);
        tmp.Session.Db.Catalog.SetPick(new[] { pending }, Pick.Pending);
        tmp.Session.Db.Catalog.SetPick(new[] { accepted }, Pick.Accepted);
        foreach (long id in new[] { rejected, none, pending, accepted })
            tmp.Session.Db.Catalog.SetLocation(id, 10, 20);

        long[] ordered = tmp.Session.Db.Catalog.GetGeoPoints(null)
            .OrderByDescending(point => point.Rank)
            .Select(point => point.PhotoId)
            .ToArray();

        Assert.Equal(new[] { accepted, pending, none, rejected }, ordered);
    }
}
