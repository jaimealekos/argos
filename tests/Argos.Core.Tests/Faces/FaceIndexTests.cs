using Argos.Core.Faces;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class FaceIndexTests
{
    [Fact]
    public void LoadReadsOnlyRequestedModelAndFaces()
    {
        using var tmp = new TempDir();
        using var store = VectorStore.Open(tmp.Root, JournalMode.Delete);
        store.PutFaceVector(1, Faces.Model, Faces.Unit(new Random(1)));
        store.PutFaceVector(2, Faces.Model, Faces.Unit(new Random(2)));
        store.PutFaceVector(3, "otro-modelo", Faces.Unit(new Random(3)));

        FaceIndex index = FaceIndex.Load(store, Faces.Model, new long[] { 1, 2, 3 });

        Assert.Equal(2, index.Count);
        Assert.Equal(1.0, index.Similarity(1, 1), 5);
        Assert.Equal(1.0, index.Similarity(2, 2), 5);
    }

    [Fact]
    public void NearestMatchesNaiveCalculation()
    {
        var random = new Random(42);
        var vectors = new Dictionary<long, float[]>();
        for (long id = 1; id <= 200; id++)
            vectors[id] = Faces.Unit(random);
        FaceIndex index = FaceIndex.Create(vectors);
        float[] query = Faces.Unit(new Random(7));

        const int k = 10;
        var expected = vectors
            .Select(pair => (FaceId: pair.Key, Similarity: Faces.Cosine(query, pair.Value)))
            .OrderByDescending(item => item.Similarity)
            .ThenBy(item => item.FaceId)
            .Take(k)
            .ToArray();

        IReadOnlyList<(long FaceId, float Similarity)> actual = index.Nearest(query, k);

        Assert.Equal(expected.Length, actual.Count);
        for (int position = 0; position < expected.Length; position++)
        {
            Assert.Equal(expected[position].FaceId, actual[position].FaceId);
            Assert.True(Math.Abs(expected[position].Similarity - actual[position].Similarity) < 1e-3);
        }
    }

    [Fact]
    public void NearestNormalizesVectorsOfAnyNorm()
    {
        var random = new Random(99);
        var vectors = new Dictionary<long, float[]>();
        for (long id = 1; id <= 50; id++)
            vectors[id] = Faces.Unit(random).Select(value => value * 3f).ToArray();
        FaceIndex index = FaceIndex.Create(vectors);
        float[] queryUnit = Faces.Unit(new Random(4));
        float[] query = queryUnit.Select(value => value * 2f).ToArray();

        const int k = 5;
        var expected = vectors
            .Select(pair => (FaceId: pair.Key, Similarity: Faces.Cosine(queryUnit, Faces.Normalize(pair.Value.ToArray()))))
            .OrderByDescending(item => item.Similarity)
            .ThenBy(item => item.FaceId)
            .Take(k)
            .ToArray();

        IReadOnlyList<(long FaceId, float Similarity)> actual = index.Nearest(query, k);

        Assert.Equal(expected.Select(item => item.FaceId), actual.Select(item => item.FaceId));
        for (int position = 0; position < expected.Length; position++)
            Assert.True(Math.Abs(expected[position].Similarity - actual[position].Similarity) < 1e-3);
    }

    [Fact]
    public void NearestHonoursFilter()
    {
        var random = new Random(3);
        var vectors = new Dictionary<long, float[]>();
        for (long id = 1; id <= 20; id++)
            vectors[id] = Faces.Unit(random);
        FaceIndex index = FaceIndex.Create(vectors);

        IReadOnlyList<(long FaceId, float Similarity)> result =
            index.Nearest(vectors[5], 5, id => id % 2 == 0);

        Assert.NotEmpty(result);
        Assert.All(result, item => Assert.True(item.FaceId % 2 == 0));
    }

    [Fact]
    public void SimilarityOfUnknownFaceThrows()
    {
        var vectors = new Dictionary<long, float[]> { [1] = Faces.Unit(new Random(1)) };
        FaceIndex index = FaceIndex.Create(vectors);

        Assert.Throws<ArgumentException>(() => index.Similarity(1, 2));
    }
}
