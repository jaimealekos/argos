using Argos.Core.Collections;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class FaceClusterServiceTests
{
    [Fact]
    public void GroupsUnconfirmedFacesWithoutSuggestion()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(21);

        for (int group = 0; group < 3; group++)
        {
            float[] center = Faces.Unit(random);
            for (int index = 0; index < 20; index++)
                Faces.AddFaceWithVector(session, group * 20 + index, Faces.Around(random, center, Faces.Noise),
                    null, FaceState.Unconfirmed);
        }

        long personId = catalog.CreatePerson("B");
        long suggested = Faces.AddFaceWithVector(session, 900, Faces.Unit(new Random(4)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[] { new FaceSuggestion(suggested, personId, 0.8) });

        ClusterResult result = new FaceClusterService(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Clusters);
        Assert.Equal(0, result.Singletons);
        Assert.Null(catalog.GetFace(suggested)!.ClusterId);

        long[] clusterIds = catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed))
            .Where(face => face.ClusterId is not null)
            .Select(face => face.ClusterId!.Value)
            .Distinct()
            .ToArray();
        Assert.Equal(3, clusterIds.Length);
    }

    [Fact]
    public void SmallGroupsBecomeSingletons()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var random = new Random(31);

        float[] center = Faces.Unit(random);
        long isolated = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(8)), null, FaceState.Unconfirmed);
        for (int index = 0; index < 6; index++)
            Faces.AddFaceWithVector(session, 1 + index, Faces.Around(random, center, Faces.Noise), null, FaceState.Unconfirmed);

        ClusterResult result = new FaceClusterService(session).Run(Faces.Model, null, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Clusters);
        Assert.Equal(1, result.Singletons);
        Assert.Null(session.Db.Catalog.GetFace(isolated)!.ClusterId);
    }
}
