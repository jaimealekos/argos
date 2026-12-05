using System.Numerics.Tensors;
using Argos.Core.Model;

namespace Argos.Core.Faces;

/// <summary>Agrupa caras parecidas y devuelve, por cara, su grupo o null si es suelta.</summary>
public interface IFaceClusterer
{
    /// <summary>Agrupa las caras del índice; el id de grupo es el menor face_id del grupo.</summary>
    IReadOnlyDictionary<long, long?> Cluster(FaceIndex index, IReadOnlyCollection<long> faceIds, FaceOptions o, CancellationToken ct);
}

/// <summary>Agrupación Chinese Whispers sobre un grafo kNN ponderado por similitud.</summary>
public sealed class ChineseWhispersClusterer : IFaceClusterer
{
    private const int QueryBlock = 64;
    private const int CancellationStride = 256;

    /// <inheritdoc />
    public IReadOnlyDictionary<long, long?> Cluster(FaceIndex index, IReadOnlyCollection<long> faceIds, FaceOptions o, CancellationToken ct)
    {
        if (index is null)
            throw new ArgumentNullException(nameof(index));
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        if (o is null)
            throw new ArgumentNullException(nameof(o));

        if (index.Count == 0)
            return new Dictionary<long, long?>();

        int[] nodes = BuildNodes(index, faceIds);
        if (nodes.Length == 0)
            return new Dictionary<long, long?>();

        int neighbors = Math.Max(1, o.ClusterNeighbors);
        List<(int Neighbor, float Similarity)>[] graph =
            BuildGraph(index, nodes, neighbors, (float)o.ClusterEdgeThreshold, ct);
        ct.ThrowIfCancellationRequested();

        int[] labels = new int[index.Count];
        for (int row = 0; row < labels.Length; row++)
            labels[row] = row;

        var order = new int[nodes.Length];
        Array.Copy(nodes, order, nodes.Length);

        var random = new Random(o.Seed);
        for (int iteration = 0; iteration < o.Iterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();
            Shuffle(order, random);
            bool changed = false;
            for (int position = 0; position < order.Length; position++)
            {
                if ((position % CancellationStride) == 0)
                    ct.ThrowIfCancellationRequested();
                int node = order[position];
                var totals = new Dictionary<int, double>();
                foreach ((int neighbor, float similarity) in graph[node])
                {
                    int label = labels[neighbor];
                    totals[label] = totals.TryGetValue(label, out double total) ? total + similarity : similarity;
                }
                if (totals.Count == 0)
                    continue;

                int bestLabel = labels[node];
                double bestTotal = double.MinValue;
                foreach ((int label, double total) in totals.OrderBy(pair => pair.Key))
                {
                    if (total > bestTotal)
                    {
                        bestTotal = total;
                        bestLabel = label;
                    }
                }
                if (bestLabel != labels[node])
                {
                    labels[node] = bestLabel;
                    changed = true;
                }
            }
            if (!changed)
                break;
        }

        var groups = new Dictionary<int, List<int>>();
        foreach (int node in nodes)
        {
            if (!groups.TryGetValue(labels[node], out List<int>? members))
            {
                members = new List<int>();
                groups[labels[node]] = members;
            }
            members.Add(node);
        }

        var result = new Dictionary<long, long?>(nodes.Length);
        foreach (List<int> members in groups.Values)
        {
            long clusterId = members.Min(index.GetFaceId);
            foreach (int node in members)
                result[index.GetFaceId(node)] = members.Count >= o.MinClusterSize ? clusterId : null;
        }
        return result;
    }

    /// <summary>Filas del índice que pide el conjunto de caras.</summary>
    private static int[] BuildNodes(FaceIndex index, IReadOnlyCollection<long> faceIds)
    {
        var requested = new HashSet<long>(faceIds);
        var nodes = new List<int>(index.Count);
        for (int row = 0; row < index.Count; row++)
        {
            if (requested.Contains(index.GetFaceId(row)))
                nodes.Add(row);
        }
        return nodes.ToArray();
    }

    /// <summary>Grafo kNN: por cada cara, sus vecinos con similitud mayor o igual que el umbral.</summary>
    private static List<(int Neighbor, float Similarity)>[] BuildGraph(FaceIndex index, int[] nodes, int k,
        float minSimilarity, CancellationToken ct)
    {
        int dimension = index.Dimension;
        var neighbors = new (int Neighbor, float Similarity)[index.Count][];
        int blocks = (nodes.Length + QueryBlock - 1) / QueryBlock;

        Parallel.For(0, blocks, block =>
        {
            if (ct.IsCancellationRequested)
                return;

            int start = block * QueryBlock;
            int size = Math.Min(QueryBlock, nodes.Length - start);
            var queries = new float[size * dimension];
            var tops = new TopK[size];
            for (int q = 0; q < size; q++)
            {
                index.GetRow(nodes[start + q]).CopyTo(queries.AsSpan(q * dimension, dimension));
                tops[q] = new TopK(k);
            }

            for (int target = 0; target < nodes.Length; target++)
            {
                if ((target % CancellationStride) == 0 && ct.IsCancellationRequested)
                    return;

                int targetNode = nodes[target];
                ReadOnlySpan<float> targetRow = index.GetRow(targetNode);
                for (int q = 0; q < size; q++)
                {
                    int node = nodes[start + q];
                    if (node == targetNode)
                        continue;
                    float similarity = TensorPrimitives.Dot(queries.AsSpan(q * dimension, dimension), targetRow);
                    if (similarity >= minSimilarity)
                        tops[q].Add(targetNode, similarity);
                }
            }

            for (int q = 0; q < size; q++)
                neighbors[nodes[start + q]] = tops[q].ToList()
                    .Select(item => ((int)item.FaceId, item.Similarity))
                    .ToArray();
        });

        ct.ThrowIfCancellationRequested();
        var graph = new List<(int, float)>[index.Count];
        foreach (int node in nodes)
            graph[node] = new List<(int, float)>(neighbors[node]);
        return graph;
    }

    private static void Shuffle(int[] values, Random random)
    {
        for (int index = values.Length - 1; index > 0; index--)
        {
            int other = random.Next(index + 1);
            (values[index], values[other]) = (values[other], values[index]);
        }
    }
}
