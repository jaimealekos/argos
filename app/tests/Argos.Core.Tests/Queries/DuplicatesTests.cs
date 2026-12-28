using System;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class DuplicatesTests
{
    [Fact]
    public void FindGroupsNearHashesAndIgnoresDistantOrMissingOnes()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long near1 = Queries.AddPhoto(db, "A/a.jpg");
        long near2 = Queries.AddPhoto(db, "A/b.jpg");
        long far = Queries.AddPhoto(db, "A/c.jpg");
        long withoutHash = Queries.AddPhoto(db, "A/d.jpg");
        db.Catalog.SetPHash(near1, 0b000);
        db.Catalog.SetPHash(near2, 0b111);
        db.Catalog.SetPHash(far, (1L << 20) - 1);

        var groups = Duplicates.Find(db);

        var group = Assert.Single(groups);
        Assert.Equal(new[] { near1, near2 }, group.PhotoIds);
        Assert.Equal(3, group.MaxDistance);
        Assert.DoesNotContain(far, group.PhotoIds);
        Assert.DoesNotContain(withoutHash, group.PhotoIds);
    }

    [Fact]
    public void OneDifferentBitInEachBlockStillGroups()
    {
        // Un bit distinto en cada bloque: distancia 4, dentro del umbral por defecto (6);
        // ningún bloque coincide exactamente y aun así debe agruparse.
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long zero = Queries.AddPhoto(db, "A/a.jpg");
        long spread = Queries.AddPhoto(db, "A/b.jpg");
        db.Catalog.SetPHash(zero, 0L);
        db.Catalog.SetPHash(spread, (1L << 0) | (1L << 16) | (1L << 32) | (1L << 48));

        var group = Assert.Single(Duplicates.Find(db, maxDistance: 6));

        Assert.Equal(new[] { zero, spread }, group.PhotoIds);
        Assert.Equal(4, group.MaxDistance);
    }

    [Fact]
    public void MaxDistanceAboveSupportedRangeThrows()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => Duplicates.Find(db, maxDistance: 16));

        Assert.Contains("15", exception.Message);
    }

    [Fact]
    public void TransitiveGroupsMerge()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long first = Queries.AddPhoto(db, "A/a.jpg");
        long middle = Queries.AddPhoto(db, "A/b.jpg");
        long last = Queries.AddPhoto(db, "A/c.jpg");
        db.Catalog.SetPHash(first, 0b0000);
        db.Catalog.SetPHash(middle, 0b0011);
        db.Catalog.SetPHash(last, 0b1111);

        var group = Assert.Single(Duplicates.Find(db, maxDistance: 3));

        Assert.Equal(new[] { first, middle, last }, group.PhotoIds);
        Assert.Equal(4, group.MaxDistance);
    }

    [Fact]
    public void FindWithoutHashesReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Queries.AddPhoto(db, "A/a.jpg");
        Queries.AddPhoto(db, "A/b.jpg");

        Assert.Empty(Duplicates.Find(db));
    }
}
