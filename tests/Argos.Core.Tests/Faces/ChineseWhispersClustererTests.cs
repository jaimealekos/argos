using System.Diagnostics;
using Argos.Core.Faces;
using Xunit;

namespace Argos.Core.Tests.Faces;

public class ChineseWhispersClustererTests
{
    [Fact]
    public void ThreeSyntheticGroupsGiveThreePureClusters()
    {
        (Dictionary<long, float[]> vectors, Dictionary<long, int> truth) = BuildGroups(seed: 123, perGroup: 30);
        FaceIndex index = FaceIndex.Create(vectors);
        var clusterer = new ChineseWhispersClusterer();

        IReadOnlyDictionary<long, long?> result = clusterer.Cluster(
            index, vectors.Keys.ToArray(), new FaceOptions(), TestContext.Current.CancellationToken);

        long[] clusterIds = result.Values.Where(value => value is not null).Select(value => value!.Value).Distinct().ToArray();
        Assert.Equal(3, clusterIds.Length);
        Assert.All(result.Values, value => Assert.NotNull(value));

        foreach (long clusterId in clusterIds)
        {
            long[] members = result.Where(pair => pair.Value == clusterId).Select(pair => pair.Key).ToArray();
            int[] counts = members.GroupBy(member => truth[member]).Select(group => group.Count()).ToArray();
            double purity = (double)counts.Max() / members.Length;
            Assert.True(purity >= 0.95, $"El grupo {clusterId} tiene pureza {purity:F2}.");
        }
    }

    [Fact]
    public void SameSeedGivesSameResult()
    {
        (Dictionary<long, float[]> vectors, _) = BuildGroups(seed: 77, perGroup: 25);
        FaceIndex index = FaceIndex.Create(vectors);
        var clusterer = new ChineseWhispersClusterer();
        var options = new FaceOptions();

        IReadOnlyDictionary<long, long?> first =
            clusterer.Cluster(index, vectors.Keys.ToArray(), options, TestContext.Current.CancellationToken);
        IReadOnlyDictionary<long, long?> second =
            clusterer.Cluster(index, vectors.Keys.ToArray(), options, TestContext.Current.CancellationToken);

        Assert.Equal(first.Count, second.Count);
        foreach ((long faceId, long? clusterId) in first)
            Assert.Equal(clusterId, second[faceId]);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void ClusterTwentyThousandGroupedFacesFormsClusters()
    {
        const int groupCount = 20;
        const int perGroup = 1000;
        var random = new Random(2024);
        var vectors = new Dictionary<long, float[]>(groupCount * perGroup);
        var truth = new Dictionary<long, int>(groupCount * perGroup);
        long id = 1;
        for (int group = 0; group < groupCount; group++)
        {
            float[] center = Faces.Unit(random);
            for (int i = 0; i < perGroup; i++)
            {
                vectors[id] = Faces.Around(random, center, Faces.Noise);
                truth[id] = group;
                id++;
            }
        }

        FaceIndex index = FaceIndex.Create(vectors);
        var watch = Stopwatch.StartNew();
        IReadOnlyDictionary<long, long?> result = new ChineseWhispersClusterer().Cluster(
            index, vectors.Keys.ToArray(), new FaceOptions(), TestContext.Current.CancellationToken);
        watch.Stop();

        long[] clusterIds = result.Values.Where(value => value is not null).Select(value => value!.Value).Distinct().ToArray();
        Assert.Equal(groupCount, clusterIds.Length);
        foreach (long clusterId in clusterIds)
        {
            long[] members = result.Where(pair => pair.Value == clusterId).Select(pair => pair.Key).ToArray();
            int[] counts = members.GroupBy(member => truth[member]).Select(group => group.Count()).ToArray();
            double purity = (double)counts.Max() / members.Length;
            Assert.True(purity >= 0.95, $"El grupo {clusterId} tiene pureza {purity:F2}.");
        }
        Assert.True(watch.Elapsed.TotalSeconds < 60, $"La agrupación tardó {watch.Elapsed.TotalSeconds:F1} s.");
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void ClusterThirtyThousandFacesUnderThirtySeconds()
    {
        var random = new Random(9);
        var vectors = new Dictionary<long, float[]>(30000);
        for (long id = 1; id <= 30000; id++)
            vectors[id] = Faces.Unit(random);
        FaceIndex index = FaceIndex.Create(vectors);
        var clusterer = new ChineseWhispersClusterer();

        var watch = Stopwatch.StartNew();
        clusterer.Cluster(index, vectors.Keys.ToArray(), new FaceOptions(), TestContext.Current.CancellationToken);
        watch.Stop();

        Assert.True(watch.Elapsed.TotalSeconds < 30, $"La agrupación tardó {watch.Elapsed.TotalSeconds:F1} s.");
    }

    private static (Dictionary<long, float[]> Vectors, Dictionary<long, int> Truth) BuildGroups(int seed, int perGroup)
    {
        var random = new Random(seed);
        var vectors = new Dictionary<long, float[]>();
        var truth = new Dictionary<long, int>();
        long id = 1;
        for (int group = 0; group < 3; group++)
        {
            float[] center = Faces.Unit(random);
            for (int index = 0; index < perGroup; index++)
            {
                vectors[id] = Faces.Around(random, center, Faces.Noise);
                truth[id] = group;
                id++;
            }
        }
        return (vectors, truth);
    }
}
