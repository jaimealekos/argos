using System;
using System.Linq;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class VectorStoreTests
{
    private static float[] Vector() => Enumerable.Range(0, 512).Select(i => i * 0.1f).ToArray();

    [Fact]
    public void RoundTripVectorsFilteringByModel()
    {
        using var tmp = new TempDir();
        using var store = VectorStore.Open(tmp.Root, JournalMode.Delete);

        float[] v = Vector();
        store.PutFaceVector(1, "m1", v);
        store.PutImageVector(10, "m1", v);

        var faceVectors = store.GetFaceVectors("m1");
        Assert.Single(faceVectors);
        Assert.Equal(v, faceVectors[1]);

        Assert.Empty(store.GetFaceVectors("otro-modelo"));

        var imageVectors = store.GetImageVectors("m1");
        Assert.Single(imageVectors);
        Assert.Equal(v, imageVectors[10]);
    }

    [Fact]
    public void FilterByListOfIdsAndDelete()
    {
        using var tmp = new TempDir();
        using var store = VectorStore.Open(tmp.Root, JournalMode.Delete);

        float[] v = Vector();
        store.PutFaceVector(1, "m1", v);
        store.PutFaceVector(2, "m1", v);

        var onlyTwo = store.GetFaceVectors("m1", new[] { 2L });
        Assert.Single(onlyTwo);
        Assert.True(onlyTwo.ContainsKey(2));

        store.DeleteFaceVectors(new[] { 1L });
        Assert.False(store.GetFaceVectors("m1").ContainsKey(1));

        store.DeleteImageVector(10);
        Assert.Empty(store.GetImageVectors("m1"));
    }

    [Fact]
    public void FilterWithEmptyIdListReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var store = VectorStore.Open(tmp.Root, JournalMode.Delete);
        store.PutFaceVector(1, "m1", Vector());

        Assert.Empty(store.GetFaceVectors("m1", Array.Empty<long>()));
    }

    [Fact]
    public void ReplacesVectorForSameFaceModelPair()
    {
        using var tmp = new TempDir();
        using var store = VectorStore.Open(tmp.Root, JournalMode.Delete);

        store.PutFaceVector(1, "m1", new[] { 1f, 2f });
        store.PutFaceVector(1, "m1", new[] { 3f, 4f });

        Assert.Equal(new[] { 3f, 4f }, store.GetFaceVectors("m1")[1]);
    }
}
