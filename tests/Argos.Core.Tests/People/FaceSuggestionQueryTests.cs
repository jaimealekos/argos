using System.Collections.Generic;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.People;

/// <summary>Filtro de caras por persona sugerida (selector de retrato, docs/DISENO.md §8.4).</summary>
public class FaceSuggestionQueryTests
{
    [Fact]
    public void FaceQueryFiltersBySuggestedPerson()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        long folderId = db.Catalog.EnsureFolder("A");
        long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        long ana = db.Catalog.CreatePerson("Ana");
        long luis = db.Catalog.CreatePerson("Luis");
        long suggested = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, null));
        long other = db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0, 0, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, null));
        db.Catalog.SetSuggestions(new[]
        {
            new FaceSuggestion(suggested, ana, 0.9),
            new FaceSuggestion(other, luis, 0.9),
        });

        IReadOnlyList<Face> result = db.Catalog.GetFaces(new FaceQuery(
            State: FaceState.Unconfirmed, HasPerson: false, SuggestedPersonId: ana));

        Assert.Equal(suggested, Assert.Single(result).Id);
        Assert.Equal(2, db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed)).Count);
    }
}
