using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogSetTakenTests
{
    [Fact]
    public void SetTakenInBatchIsOneUndoStep()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long first = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/1.jpg"));
        long second = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/2.jpg"));
        long third = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/3.jpg"));

        db.Catalog.SetTaken(new[] { first, second, third }, "1978-01-01T00:00:00");

        Assert.All(new[] { first, second, third },
            id => Assert.Equal("1978-01-01T00:00:00", db.Catalog.GetPhoto(id)!.Taken));
        Assert.Equal("Fecha en 3 fotos", db.Undo.UndoDescription);

        db.Undo.Undo();

        Assert.All(new[] { first, second, third }, id => Assert.Null(db.Catalog.GetPhoto(id)!.Taken));
        Assert.True(db.Undo.CanRedo);

        db.Undo.Redo();

        Assert.All(new[] { first, second, third },
            id => Assert.Equal("1978-01-01T00:00:00", db.Catalog.GetPhoto(id)!.Taken));
    }
}
