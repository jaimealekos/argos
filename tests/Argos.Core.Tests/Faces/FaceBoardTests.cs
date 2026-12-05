using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class FaceBoardTests
{
    [Fact]
    public void NameCreatesPersonConfirmsAndUndoRestoresEverything()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long face1 = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long face2 = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);

        var board = new FaceBoard(session);
        board.Name(new[] { face1, face2 }, "Nueva");

        Person? person = catalog.FindPersonByName("Nueva");
        Assert.NotNull(person);
        Assert.Equal(FaceState.Confirmed, catalog.GetFace(face1)!.State);
        Assert.Equal(person!.Id, catalog.GetFace(face1)!.PersonId);
        Assert.Equal(person.Id, catalog.GetFace(face2)!.PersonId);

        session.Db.Undo.Undo();

        Assert.Null(catalog.FindPersonByName("Nueva"));
        Assert.Equal(FaceState.Unconfirmed, catalog.GetFace(face1)!.State);
        Assert.Null(catalog.GetFace(face1)!.PersonId);
        Assert.False(session.Db.Undo.CanUndo);
    }

    [Fact]
    public void NameWithEmptyNameThrows()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long faceId = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        var board = new FaceBoard(session);

        var exception = Assert.Throws<ArgumentException>(() => board.Name(new[] { faceId }, "   "));

        Assert.Contains("El nombre de la persona no puede estar vacío.", exception.Message);
    }

    [Fact]
    public void ConfirmAssignsSuggestedPersonAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long faceId = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, 0.8) });

        new FaceBoard(session).Confirm(new[] { faceId });

        Face face = catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Confirmed, face.State);
        Assert.Equal(personId, face.PersonId);
        Assert.Null(face.SuggestedPersonId);

        session.Db.Undo.Undo();

        Face restored = catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Unconfirmed, restored.State);
        Assert.Null(restored.PersonId);
        Assert.Equal(personId, restored.SuggestedPersonId);
        Assert.Equal(0.8, restored.SuggestedScore);
    }

    [Fact]
    public void IgnoreMarksFacesIgnoredAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long faceId = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);

        new FaceBoard(session).Ignore(new[] { faceId });
        Assert.Equal(FaceState.Ignored, catalog.GetFace(faceId)!.State);

        session.Db.Undo.Undo();
        Assert.Equal(FaceState.Unconfirmed, catalog.GetFace(faceId)!.State);
    }

    [Fact]
    public void ConfirmAllAboveConfirmsOnlyAboveThreshold()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long above = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long exact = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        long below = Faces.AddFaceWithVector(session, 2, Faces.Unit(new Random(3)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[]
        {
            new FaceSuggestion(above, personId, 0.8),
            new FaceSuggestion(exact, personId, 0.6),
            new FaceSuggestion(below, personId, 0.5),
        });

        int count = new FaceBoard(session).ConfirmAllAbove(0.6);

        Assert.Equal(2, count);
        Assert.Equal(FaceState.Confirmed, catalog.GetFace(above)!.State);
        Assert.Equal(FaceState.Confirmed, catalog.GetFace(exact)!.State);
        Assert.Equal(FaceState.Unconfirmed, catalog.GetFace(below)!.State);
        Assert.Equal(personId, catalog.GetFace(below)!.SuggestedPersonId);
    }

    [Fact]
    public void ConfirmAllAboveUndoRestoresSuggestions()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long first = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long second = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[]
        {
            new FaceSuggestion(first, personId, 0.9),
            new FaceSuggestion(second, personId, 0.7),
        });

        new FaceBoard(session).ConfirmAllAbove(0.6);
        Assert.All(new[] { first, second }, faceId => Assert.Equal(FaceState.Confirmed, catalog.GetFace(faceId)!.State));

        session.Db.Undo.Undo();

        Assert.All(new[] { first, second }, faceId =>
        {
            Face face = catalog.GetFace(faceId)!;
            Assert.Equal(FaceState.Unconfirmed, face.State);
            Assert.Null(face.PersonId);
            Assert.Equal(personId, face.SuggestedPersonId);
        });
    }

    [Fact]
    public void RejectClearsSuggestionAndClusterAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long faceId = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, 0.8) });
        catalog.SetClusters(new Dictionary<long, long?> { [faceId] = faceId });

        new FaceBoard(session).Reject(new[] { faceId });

        Face face = catalog.GetFace(faceId)!;
        Assert.Null(face.SuggestedPersonId);
        Assert.Null(face.ClusterId);
        Assert.Equal(FaceState.Unconfirmed, face.State);

        session.Db.Undo.Undo();

        Face restored = catalog.GetFace(faceId)!;
        Assert.Equal(personId, restored.SuggestedPersonId);
        Assert.Equal(faceId, restored.ClusterId);
    }

    [Fact]
    public void LoadGroupsSuggestionsClustersAndLoose()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long suggestedHigh = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long suggestedLow = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        long clusterFirst = Faces.AddFaceWithVector(session, 2, Faces.Unit(new Random(3)), null, FaceState.Unconfirmed);
        long clusterSecond = Faces.AddFaceWithVector(session, 3, Faces.Unit(new Random(4)), null, FaceState.Unconfirmed);
        long loose = Faces.AddFaceWithVector(session, 4, Faces.Unit(new Random(5)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[]
        {
            new FaceSuggestion(suggestedHigh, personId, 0.8),
            new FaceSuggestion(suggestedLow, personId, 0.6),
        });
        catalog.SetClusters(new Dictionary<long, long?> { [clusterFirst] = clusterFirst, [clusterSecond] = clusterFirst });

        IReadOnlyList<BoardGroup> groups = new FaceBoard(session).Load();

        Assert.Equal(3, groups.Count);
        BoardGroup suggestion = groups[0];
        Assert.Equal(BoardGroupKind.Suggestion, suggestion.Kind);
        Assert.Equal(personId, suggestion.PersonId);
        Assert.Equal("Ana", suggestion.Title);
        Assert.Equal(new[] { suggestedHigh, suggestedLow }, suggestion.Faces.Select(face => face.FaceId).ToArray());

        BoardGroup cluster = groups[1];
        Assert.Equal(BoardGroupKind.Cluster, cluster.Kind);
        Assert.Null(cluster.PersonId);
        Assert.Equal("Grupo de 2 caras", cluster.Title);
        Assert.Equal(2, cluster.Faces.Count);

        BoardGroup looseGroup = groups[2];
        Assert.Equal(BoardGroupKind.Loose, looseGroup.Kind);
        Assert.Equal(new[] { loose }, looseGroup.Faces.Select(face => face.FaceId).ToArray());
    }

    [Fact]
    public void LoadScopesSuggestionsByFolder()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long inA = Faces.AddFaceInFolder(session, "A/a.jpg", Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long inB = Faces.AddFaceInFolder(session, "B/b.jpg", Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[]
        {
            new FaceSuggestion(inA, personId, 0.8),
            new FaceSuggestion(inB, personId, 0.7),
        });

        var board = new FaceBoard(session);
        BoardGroup groupA = Assert.Single(board.Load("A"));
        Assert.Equal(new[] { inA }, groupA.Faces.Select(face => face.FaceId).ToArray());
        BoardGroup groupB = Assert.Single(board.Load("B"));
        Assert.Equal(new[] { inB }, groupB.Faces.Select(face => face.FaceId).ToArray());
        BoardGroup all = Assert.Single(board.Load());
        Assert.Equal(2, all.Faces.Count);
    }

    [Fact]
    public void ClusterFacesAreOrderedBySimilarityToCentroid()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        var random = new Random(3);
        float[] center = Faces.Unit(random);
        float[] orthogonal = Faces.Orthogonal(random, center);
        long near = Faces.AddFaceWithVector(session, 0, center, null, FaceState.Unconfirmed);
        long middle = Faces.AddFaceWithVector(session, 1, Faces.Combine(center, orthogonal, 0.9), null, FaceState.Unconfirmed);
        long far = Faces.AddFaceWithVector(session, 2,
            Faces.Combine(center, Faces.Orthogonal(random, center), 0.5), null, FaceState.Unconfirmed);
        catalog.SetClusters(new Dictionary<long, long?> { [near] = near, [middle] = near, [far] = near });
        catalog.MarkAnalyzed(catalog.GetFace(near)!.PhotoId, "faces", Faces.Model, "hash");

        BoardGroup cluster = new FaceBoard(session).Load().Single(group => group.Kind == BoardGroupKind.Cluster);

        Assert.Equal(near, cluster.Faces[0].FaceId);
        Assert.All(cluster.Faces, face => Assert.NotNull(face.Score));
        Assert.True(cluster.Faces[0].Score >= cluster.Faces[1].Score);
        Assert.True(cluster.Faces[1].Score >= cluster.Faces[2].Score);
    }

    [Fact]
    public void LooseGroupContainsEveryLooseFaceInFaceIdOrder()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long[] expected = Faces.SeedLooseFaces(session, 1_200);

        BoardGroup loose = new FaceBoard(session).Load().Single(group => group.Kind == BoardGroupKind.Loose);

        Assert.Equal(expected, loose.Faces.Select(face => face.FaceId).ToArray());
        Assert.All(loose.Faces, face => Assert.Null(face.Score));
    }

    [Fact]
    public void LooseGroupLeavesOutSuggestedAndClusteredFaces()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long[] expected = Faces.SeedLooseFaces(session, 3);
        long suggested = Faces.AddFaceWithVector(session, 5_000, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long clusterFirst = Faces.AddFaceWithVector(session, 5_001, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        long clusterSecond = Faces.AddFaceWithVector(session, 5_002, Faces.Unit(new Random(3)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[] { new FaceSuggestion(suggested, personId, 0.8) });
        catalog.SetClusters(new Dictionary<long, long?> { [clusterFirst] = clusterFirst, [clusterSecond] = clusterFirst });

        IReadOnlyList<BoardGroup> groups = new FaceBoard(session).Load();

        Assert.Equal(3, groups.Count);
        Assert.Equal(new[] { suggested }, groups.Single(group => group.Kind == BoardGroupKind.Suggestion)
            .Faces.Select(face => face.FaceId).ToArray());
        Assert.Equal(new[] { clusterFirst, clusterSecond }, groups.Single(group => group.Kind == BoardGroupKind.Cluster)
            .Faces.Select(face => face.FaceId).ToArray());
        BoardGroup loose = groups.Single(group => group.Kind == BoardGroupKind.Loose);
        Assert.Equal(expected, loose.Faces.Select(face => face.FaceId).ToArray());
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void LooseGroupBuildsTwentyThousandFacesWithinBudget()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Faces.SeedLooseFaces(session, 20_000);

        var watch = Stopwatch.StartNew();
        BoardGroup loose = new FaceBoard(session).Load().Single(group => group.Kind == BoardGroupKind.Loose);
        watch.Stop();

        Assert.Equal(20_000, loose.Faces.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2),
            $"Construir 20.000 caras sueltas tardó {watch.Elapsed.TotalMilliseconds:0} ms.");
    }

    [Fact]
    public void WritesOnReadOnlySessionThrow()
    {
        using var tmp = new TempDir();
        using var writer = CollectionSession.Open(tmp.Root);
        long faceId = Faces.AddFaceWithVector(writer, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);

        using var reader = CollectionSession.Open(tmp.Root);
        Assert.True(reader.ReadOnly);

        var board = new FaceBoard(reader);
        Assert.Throws<ReadOnlyCatalogException>(() => board.Name(new[] { faceId }, "X"));
        Assert.Throws<ReadOnlyCatalogException>(() => board.Reject(new[] { faceId }));
    }

    [Fact]
    public void SeparateMovesSelectedFacesToOwnGroupAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long a = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long b = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        long c = Faces.AddFaceWithVector(session, 2, Faces.Unit(new Random(3)), null, FaceState.Unconfirmed);
        catalog.SetClusters(new Dictionary<long, long?> { [a] = a, [b] = a, [c] = a });

        new FaceBoard(session).Separate(new[] { b, c });

        long? groupA = catalog.GetFace(a)!.ClusterId;
        long? groupB = catalog.GetFace(b)!.ClusterId;
        Assert.Equal(a, groupA);
        Assert.Equal(groupB, catalog.GetFace(c)!.ClusterId);
        Assert.NotEqual(groupA, groupB);
        Assert.Equal(2, new FaceBoard(session).Load().Count(g => g.Kind == BoardGroupKind.Cluster));

        session.Db.Undo.Undo();

        Assert.All(new[] { a, b, c }, faceId => Assert.Equal(a, catalog.GetFace(faceId)!.ClusterId));
    }

    [Fact]
    public void SeparateClearsSuggestionAndCreatesOwnGroup()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long x = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long y = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        catalog.SetSuggestions(new[] { new FaceSuggestion(x, personId, 0.9), new FaceSuggestion(y, personId, 0.8) });

        new FaceBoard(session).Separate(new[] { x, y });

        Assert.Null(catalog.GetFace(x)!.SuggestedPersonId);
        Assert.NotNull(catalog.GetFace(x)!.ClusterId);
        Assert.Equal(catalog.GetFace(x)!.ClusterId, catalog.GetFace(y)!.ClusterId);
    }

    [Fact]
    public void MergeIntoClusterJoinsSelectedFacesAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long a = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);
        long b = Faces.AddFaceWithVector(session, 1, Faces.Unit(new Random(2)), null, FaceState.Unconfirmed);
        long target = Faces.AddFaceWithVector(session, 2, Faces.Unit(new Random(3)), null, FaceState.Unconfirmed);
        catalog.SetClusters(new Dictionary<long, long?> { [a] = a, [target] = target });
        catalog.SetSuggestions(new[] { new FaceSuggestion(a, catalog.CreatePerson("P"), 0.7) });

        new FaceBoard(session).MergeIntoCluster(new[] { a }, target);

        Face merged = catalog.GetFace(a)!;
        Assert.Equal(target, merged.ClusterId);
        Assert.Null(merged.SuggestedPersonId);

        session.Db.Undo.Undo();

        Face restored = catalog.GetFace(a)!;
        Assert.Equal(a, restored.ClusterId);
        Assert.NotNull(restored.SuggestedPersonId);
    }

    [Fact]
    public void MergeIntoPersonConfirmsFacesAndUndoRestores()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var catalog = session.Db.Catalog;
        long personId = catalog.CreatePerson("A");
        long faceId = Faces.AddFaceWithVector(session, 0, Faces.Unit(new Random(1)), null, FaceState.Unconfirmed);

        new FaceBoard(session).MergeIntoPerson(new[] { faceId }, personId);

        Face merged = catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Confirmed, merged.State);
        Assert.Equal(personId, merged.PersonId);

        session.Db.Undo.Undo();

        Face restored = catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Unconfirmed, restored.State);
        Assert.Null(restored.PersonId);
    }
}
