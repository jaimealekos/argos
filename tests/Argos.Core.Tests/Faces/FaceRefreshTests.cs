using Argos.Core.Collections;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class FaceRefreshTests
{
    [Fact]
    public void FirstRunSuggestsKnownPeopleAndGroupsOnlyTheRest()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(46);

        float[] known = Faces.Unit(random);
        float[] unknown = Faces.Unit(random);
        long person = catalog.CreatePerson("A");
        for (int index = 0; index < 10; index++)
            Faces.AddFaceWithVector(session, index, Faces.Around(random, known, Faces.Noise), person, FaceState.Confirmed);

        var knownPending = new List<long>();
        for (int index = 0; index < 20; index++)
            knownPending.Add(Faces.AddFaceWithVector(session, 100 + index, Faces.Around(random, known, Faces.Noise),
                null, FaceState.Unconfirmed));

        var unknownPending = new List<long>();
        for (int index = 0; index < 20; index++)
            unknownPending.Add(Faces.AddFaceWithVector(session, 200 + index, Faces.Around(random, unknown, Faces.Noise),
                null, FaceState.Unconfirmed));

        FaceRefresh.Run(session, Faces.Model, null, TestContext.Current.CancellationToken);

        foreach (long faceId in knownPending)
        {
            Face face = catalog.GetFace(faceId)!;
            Assert.Equal(person, face.SuggestedPersonId);
            Assert.Null(face.ClusterId);
        }

        long?[] unknownClusters = unknownPending.Select(id => catalog.GetFace(id)!.ClusterId).Distinct().ToArray();
        Assert.Single(unknownClusters);
        Assert.NotNull(unknownClusters[0]);
    }

    [Fact]
    public void FaceThatGainsASuggestionLeavesItsGroup()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(47);

        float[] center = Faces.Unit(random);
        var pending = new List<long>();
        for (int index = 0; index < 20; index++)
            pending.Add(Faces.AddFaceWithVector(session, index, Faces.Around(random, center, Faces.Noise),
                null, FaceState.Unconfirmed));

        FaceRefresh.Run(session, Faces.Model, null, TestContext.Current.CancellationToken);
        Assert.All(pending, id => Assert.NotNull(catalog.GetFace(id)!.ClusterId));

        long person = catalog.CreatePerson("B");
        for (int index = 0; index < 10; index++)
            Faces.AddFaceWithVector(session, 100 + index, Faces.Around(random, center, Faces.Noise), person, FaceState.Confirmed);

        FaceRefresh.Run(session, Faces.Model, null, TestContext.Current.CancellationToken);

        foreach (long faceId in pending)
        {
            Face face = catalog.GetFace(faceId)!;
            Assert.Equal(person, face.SuggestedPersonId);
            Assert.Null(face.ClusterId);
        }
    }
}
