using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class FaceSuggesterTests
{
    [Fact]
    public void SuggestsPersonFromConfirmedFacesOfTheSameGroup()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(5);

        float[] center1 = Faces.Unit(random);
        float[] center2 = Faces.Unit(random);
        float[] center3 = Faces.Unit(random);
        long personA = catalog.CreatePerson("A");

        var group1 = new List<long>();
        for (int index = 0; index < 30; index++)
        {
            bool confirmed = index < 10;
            group1.Add(Faces.AddFaceWithVector(session, index, Faces.Around(random, center1, Faces.Noise),
                confirmed ? personA : null, confirmed ? FaceState.Confirmed : FaceState.Unconfirmed));
        }
        for (int index = 0; index < 30; index++)
            Faces.AddFaceWithVector(session, 100 + index, Faces.Around(random, center2, Faces.Noise), null, FaceState.Unconfirmed);

        var group3 = new List<long>();
        for (int index = 0; index < 30; index++)
            group3.Add(Faces.AddFaceWithVector(session, 200 + index, Faces.Around(random, center3, Faces.Noise), null, FaceState.Unconfirmed));

        SuggestionResult result = new FaceSuggester(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);

        foreach (long faceId in group1.Skip(10))
        {
            Face face = catalog.GetFace(faceId)!;
            Assert.Equal(personA, face.SuggestedPersonId);
            Assert.True(face.SuggestedScore >= 0.6, $"La cara {faceId} tiene score {face.SuggestedScore}.");
        }
        foreach (long faceId in group3)
            Assert.Null(catalog.GetFace(faceId)!.SuggestedPersonId);

        Assert.True(result.Suggested >= 20);
        Assert.True(result.HighConfidence >= 20);
    }

    [Fact]
    public void SuggestsPersonAcrossAges()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(11);

        float[] center1 = Faces.Unit(random);
        float[] center2 = Faces.Combine(center1, Faces.Orthogonal(random, center1), 0.3);
        long personA = catalog.CreatePerson("A");

        for (int index = 0; index < 5; index++)
            Faces.AddFaceWithVector(session, index, Faces.Around(random, center1, Faces.Noise), personA, FaceState.Confirmed);
        for (int index = 0; index < 5; index++)
            Faces.AddFaceWithVector(session, 10 + index, Faces.Around(random, center2, Faces.Noise), personA, FaceState.Confirmed);

        var fresh = new List<long>();
        for (int index = 0; index < 10; index++)
            fresh.Add(Faces.AddFaceWithVector(session, 20 + index, Faces.Around(random, center2, Faces.Noise), null, FaceState.Unconfirmed));

        SuggestionResult result = new FaceSuggester(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);

        Assert.All(fresh, faceId => Assert.Equal(personA, catalog.GetFace(faceId)!.SuggestedPersonId));
        Assert.True(result.Suggested >= 10);
    }

    [Fact]
    public void FolderScopeLimitsSuggestedFacesButNotReferences()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(15);
        float[] center = Faces.Unit(random);
        long personA = catalog.CreatePerson("A");

        Faces.AddFaceInFolder(session, "B/referencia.jpg", Faces.Around(random, center, Faces.Noise), personA, FaceState.Confirmed);
        long target = Faces.AddFaceInFolder(session, "A/objetivo.jpg", Faces.Around(random, center, Faces.Noise), null, FaceState.Unconfirmed);
        long outside = Faces.AddFaceInFolder(session, "B/fuera.jpg", Faces.Around(random, center, Faces.Noise), null, FaceState.Unconfirmed);

        SuggestionResult result = new FaceSuggester(session).Run(Faces.Model, "A", TestContext.Current.CancellationToken);

        Assert.Equal(personA, catalog.GetFace(target)!.SuggestedPersonId);
        Assert.Null(catalog.GetFace(outside)!.SuggestedPersonId);
        Assert.Equal(1, result.Suggested);
    }

    [Fact]
    public void FacesWithoutVectorKeepTheirSuggestion()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long photoId = Faces.AddPhoto(session.Db, "fotos/sin-vector.jpg");
        long faceId = Faces.AddFace(session.Db, photoId, FaceState.Unconfirmed);
        long personId = catalog.CreatePerson("A");
        catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, 0.9) });

        new FaceSuggester(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);

        Face face = catalog.GetFace(faceId)!;
        Assert.Equal(personId, face.SuggestedPersonId);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void SuggesterOverFortyThousandFacesUnderTwentySeconds()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(123);
        long personA = catalog.CreatePerson("A");
        long folderId = catalog.EnsureFolder("fotos");

        const int confirmed = 2000;
        const int unconfirmed = 38000;
        float[] center = Faces.Unit(random);
        var vectors = new Dictionary<long, float[]>(confirmed + unconfirmed);
        var confirmedIds = new long[confirmed];
        var unconfirmedIds = new long[unconfirmed];
        long id = 1;
        for (int index = 0; index < confirmed; index++)
        {
            confirmedIds[index] = id;
            vectors[id] = Faces.Around(random, center, Faces.Noise);
            id++;
        }
        for (int index = 0; index < unconfirmed; index++)
        {
            unconfirmedIds[index] = id;
            vectors[id] = Faces.Around(random, center, Faces.Noise);
            id++;
        }
        Faces.SeedFaces(session, folderId, confirmedIds, unconfirmedIds, personA, vectors);

        var watch = Stopwatch.StartNew();
        SuggestionResult result = new FaceSuggester(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);
        watch.Stop();

        Assert.True(watch.Elapsed.TotalSeconds < 20, $"El sugeridor tardó {watch.Elapsed.TotalSeconds:F1} s.");
        Assert.True(result.Suggested >= unconfirmed, $"Solo se sugirieron {result.Suggested} de {unconfirmed}.");
    }
}
