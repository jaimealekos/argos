using System.Numerics.Tensors;
using Argos.Core.Storage;

namespace Argos.Core.Faces;

/// <summary>
/// Vectores de cara normalizados en una matriz contigua y búsqueda de vecinos
/// más cercanos por similitud coseno.
/// </summary>
public sealed class FaceIndex
{
    private const int VectorChunk = 5000;

    private readonly float[] _vectors;
    private readonly long[] _faceIds;
    private readonly Dictionary<long, int> _rowOf;
    private readonly int _dimension;

    private FaceIndex(float[] vectors, long[] faceIds, int dimension)
    {
        _vectors = vectors;
        _faceIds = faceIds;
        _dimension = dimension;
        _rowOf = new Dictionary<long, int>(faceIds.Length);
        for (int row = 0; row < faceIds.Length; row++)
            _rowOf[faceIds[row]] = row;
    }

    /// <summary>Carga los vectores de las caras indicadas para un modelo.</summary>
    public static FaceIndex Load(VectorStore store, string modelId, IReadOnlyCollection<long> faceIds)
    {
        if (store is null)
            throw new ArgumentNullException(nameof(store));
        if (modelId is null)
            throw new ArgumentNullException(nameof(modelId));
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        return Create(LoadVectors(store, modelId, faceIds));
    }

    /// <summary>Carga vectores por trozos para no superar el límite de parámetros de SQLite.</summary>
    internal static IReadOnlyDictionary<long, float[]> LoadVectors(VectorStore store, string modelId,
        IReadOnlyCollection<long> faceIds)
    {
        long[] ids = faceIds.Distinct().ToArray();
        var vectors = new Dictionary<long, float[]>(ids.Length);
        for (int start = 0; start < ids.Length; start += VectorChunk)
        {
            long[] chunk = ids[start..Math.Min(start + VectorChunk, ids.Length)];
            foreach ((long faceId, float[] vector) in store.GetFaceVectors(modelId, chunk))
                vectors[faceId] = vector;
        }
        return vectors;
    }

    /// <summary>Construye el índice a partir de vectores ya en memoria.</summary>
    internal static FaceIndex Create(IReadOnlyDictionary<long, float[]> vectors)
    {
        if (vectors is null)
            throw new ArgumentNullException(nameof(vectors));

        var ids = new List<long>(vectors.Count);
        int dimension = 0;
        foreach (long id in vectors.Keys.OrderBy(id => id))
        {
            float[] vector = vectors[id];
            if (vector is null || vector.Length == 0)
                continue;
            if (dimension == 0)
                dimension = vector.Length;
            else if (vector.Length != dimension)
                throw new ArgumentException(
                    $"Los vectores de cara deben tener la misma dimensión ({dimension} frente a {vector.Length}).", nameof(vectors));
            ids.Add(id);
        }

        var matrix = new float[ids.Count * dimension];
        for (int row = 0; row < ids.Count; row++)
            NormalizeInto(vectors[ids[row]], matrix.AsSpan(row * dimension, dimension));

        return new FaceIndex(matrix, ids.ToArray(), dimension);
    }

    /// <summary>Número de caras con vector.</summary>
    public int Count => _faceIds.Length;

    /// <summary>Dimensión de los vectores del índice.</summary>
    internal int Dimension => _dimension;

    /// <summary>Fila del vector de la cara en la matriz.</summary>
    internal ReadOnlySpan<float> GetRow(int row) => _vectors.AsSpan(row * _dimension, _dimension);

    /// <summary>Identificador de la cara de una fila.</summary>
    internal long GetFaceId(int row) => _faceIds[row];

    /// <summary>Fila de una cara, o -1 si no está en el índice.</summary>
    internal int RowOf(long faceId) => _rowOf.TryGetValue(faceId, out int row) ? row : -1;

    /// <summary>Las <paramref name="k"/> caras más parecidas a la consulta, de mayor a menor similitud.</summary>
    public IReadOnlyList<(long FaceId, float Similarity)> Nearest(ReadOnlySpan<float> query, int k, Func<long, bool>? filter = null)
    {
        if (k <= 0 || _faceIds.Length == 0)
            return Array.Empty<(long, float)>();
        if (query.Length != _dimension)
            throw new ArgumentException($"La consulta debe tener {_dimension} dimensiones, no {query.Length}.", nameof(query));

        float[] normalized = new float[_dimension];
        NormalizeInto(query, normalized);

        var merged = new TopK(k);
        var gate = new object();
        Parallel.For(0, _faceIds.Length, () => new TopK(k), (row, _, local) =>
        {
            long id = _faceIds[row];
            if (filter is null || filter(id))
                local.Add(id, TensorPrimitives.Dot(normalized, GetRow(row)));
            return local;
        }, local =>
        {
            lock (gate)
                merged.Merge(local);
        });

        return merged.ToList();
    }

    /// <summary>Búsqueda de vecinos para muchas consultas, en paralelo por fila de consulta.</summary>
    internal IReadOnlyList<IReadOnlyList<(long FaceId, float Similarity)>> NearestBatch(
        IReadOnlyList<float[]> queries, int k, Func<long, bool>? filter = null)
    {
        var results = new IReadOnlyList<(long, float)>[queries.Count];
        Parallel.For(0, queries.Count, row => results[row] = Scan(queries[row], k, filter));
        return results;
    }

    /// <summary>Similitud coseno entre dos caras del índice.</summary>
    public float Similarity(long faceA, long faceB)
    {
        int rowA = RowOf(faceA);
        int rowB = RowOf(faceB);
        if (rowA < 0 || rowB < 0)
            throw new ArgumentException($"Alguna de las caras ({faceA}, {faceB}) no está en el índice.");
        return TensorPrimitives.Dot(GetRow(rowA), GetRow(rowB));
    }

    private IReadOnlyList<(long FaceId, float Similarity)> Scan(ReadOnlySpan<float> query, int k, Func<long, bool>? filter)
    {
        float[] normalized = new float[_dimension];
        NormalizeInto(query, normalized);
        var top = new TopK(k);
        for (int row = 0; row < _faceIds.Length; row++)
        {
            long id = _faceIds[row];
            if (filter is null || filter(id))
                top.Add(id, TensorPrimitives.Dot(normalized, GetRow(row)));
        }
        return top.ToList();
    }

    private static void NormalizeInto(ReadOnlySpan<float> source, Span<float> destination)
    {
        double sum = 0;
        foreach (float value in source)
            sum += (double)value * value;
        if (sum <= 0)
        {
            source.CopyTo(destination);
            return;
        }

        float inverse = (float)(1.0 / Math.Sqrt(sum));
        for (int index = 0; index < source.Length; index++)
            destination[index] = source[index] * inverse;
    }
}

/// <summary>Montículo de tamaño k con los mejores pares (id, similitud); desempata por id ascendente.</summary>
internal sealed class TopK
{
    private readonly int _capacity;
    private readonly float[] _similarities;
    private readonly long[] _ids;
    private int _count;

    public TopK(int capacity)
    {
        _capacity = Math.Max(0, capacity);
        _similarities = new float[_capacity];
        _ids = new long[_capacity];
    }

    public void Add(long id, float similarity)
    {
        if (_capacity == 0)
            return;
        if (_count < _capacity)
        {
            _similarities[_count] = similarity;
            _ids[_count] = id;
            _count++;
            SiftUp(_count - 1);
            return;
        }
        if (IsBetter(similarity, id, _similarities[0], _ids[0]))
        {
            _similarities[0] = similarity;
            _ids[0] = id;
            SiftDown(0);
        }
    }

    /// <summary>Vuelca en este montículo todos los pares de otro.</summary>
    public void Merge(TopK other)
    {
        for (int index = 0; index < other._count; index++)
            Add(other._ids[index], other._similarities[index]);
    }

    public IReadOnlyList<(long FaceId, float Similarity)> ToList()
    {
        var result = new (long FaceId, float Similarity)[_count];
        for (int index = 0; index < _count; index++)
            result[index] = (_ids[index], _similarities[index]);
        Array.Sort(result, static (left, right) => left.Similarity != right.Similarity
            ? right.Similarity.CompareTo(left.Similarity)
            : left.FaceId.CompareTo(right.FaceId));
        return result;
    }

    private static bool IsBetter(float similarity, long id, float otherSimilarity, long otherId) =>
        similarity > otherSimilarity || (similarity == otherSimilarity && id < otherId);

    private static bool IsWorse(float similarity, long id, float otherSimilarity, long otherId) =>
        similarity < otherSimilarity || (similarity == otherSimilarity && id > otherId);

    private void SiftUp(int index)
    {
        while (index > 0)
        {
            int parent = (index - 1) / 2;
            if (!IsWorse(_similarities[index], _ids[index], _similarities[parent], _ids[parent]))
                break;
            Swap(index, parent);
            index = parent;
        }
    }

    private void SiftDown(int index)
    {
        while (true)
        {
            int left = index * 2 + 1;
            int right = left + 1;
            int worst = index;
            if (left < _count && IsWorse(_similarities[left], _ids[left], _similarities[worst], _ids[worst]))
                worst = left;
            if (right < _count && IsWorse(_similarities[right], _ids[right], _similarities[worst], _ids[worst]))
                worst = right;
            if (worst == index)
                break;
            Swap(index, worst);
            index = worst;
        }
    }

    private void Swap(int first, int second)
    {
        (_similarities[first], _similarities[second]) = (_similarities[second], _similarities[first]);
        (_ids[first], _ids[second]) = (_ids[second], _ids[first]);
    }
}
