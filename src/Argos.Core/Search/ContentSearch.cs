using System.Numerics.Tensors;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Storage;

namespace Argos.Core.Search;

/// <summary>
/// Búsqueda por contenido en lenguaje natural sobre las huellas imagen-texto de la
/// colección. Carga los vectores del modelo actual en una instantánea inmutable y la
/// reutiliza entre búsquedas hasta que <see cref="Invalidate"/> la marca como obsoleta.
/// </summary>
public sealed class ContentSearch
{
    private const int TextCacheCapacity = 32;
    private const double SimilarRelativeCutoff = 0.85;
    private const char CacheKeySeparator = '\u0000';

    private readonly CollectionSession _session;
    private readonly EngineClient _engine;
    private readonly ContentSearchOptions _options;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _hubGate = new(1, 1);
    private readonly object _publishLock = new();
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, float[]> _textCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _textCacheOrder = new();

    private volatile Snapshot? _snapshot;
    private long _generation;

    public ContentSearch(CollectionSession session, EngineClient engine, ContentSearchOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? new ContentSearchOptions();
    }

    /// <summary>Fotos presentes con vector del modelo imagen-texto actual.</summary>
    public async Task<int> IndexedCountAsync(CancellationToken ct = default)
    {
        Snapshot snapshot = await GetSnapshotAsync(ct).ConfigureAwait(false);
        return snapshot.Count;
    }

    /// <summary>Fotos más parecidas a la consulta de texto, de mayor a menor similitud.</summary>
    public async Task<IReadOnlyList<ContentHit>> SearchAsync(string query, CancellationToken ct = default)
    {
        string trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return Array.Empty<ContentHit>();

        Snapshot snapshot = await GetSnapshotAsync(ct).ConfigureAwait(false);
        if (snapshot.Count == 0)
            return Array.Empty<ContentHit>();

        string modelId = snapshot.ModelId!;
        float[] hub = await GetHubAsync(snapshot, ct).ConfigureAwait(false);
        float[] textVector = await GetTextVectorAsync(modelId, trimmed, ct).ConfigureAwait(false);
        EnsureDimensions(modelId, textVector, snapshot.Stride);

        return RankByZScore(snapshot, textVector, hub);
    }

    /// <summary>Fotos más parecidas a una concreta («más como esta»), excluyendo la propia.</summary>
    public async Task<IReadOnlyList<ContentHit>> SimilarToPhotoAsync(long photoId, CancellationToken ct = default)
    {
        Snapshot snapshot = await GetSnapshotAsync(ct).ConfigureAwait(false);
        int row = RowOf(snapshot, photoId);
        if (row < 0)
            return Array.Empty<ContentHit>();

        var query = new float[snapshot.Stride];
        Array.Copy(snapshot.Matrix, row * snapshot.Stride, query, 0, snapshot.Stride);
        return RankByRelativeCutoff(snapshot, query, row);
    }

    /// <summary>Tras un análisis: recargar la matriz en la próxima búsqueda.</summary>
    public void Invalidate()
    {
        lock (_publishLock)
        {
            _generation++;
            _snapshot = null;
        }

        lock (_cacheLock)
        {
            _textCache.Clear();
            _textCacheOrder.Clear();
        }
    }

    private async Task<Snapshot> GetSnapshotAsync(CancellationToken ct)
    {
        Snapshot? snapshot = _snapshot;
        if (snapshot is not null)
            return snapshot;

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            snapshot = _snapshot;
            if (snapshot is not null)
                return snapshot;

            long generation;
            lock (_publishLock)
                generation = _generation;

            Snapshot loaded = await LoadAsync(ct).ConfigureAwait(false);

            // Si Invalidate llegó durante la carga, esta instantánea ya nace obsoleta y no se publica.
            lock (_publishLock)
            {
                if (_generation == generation)
                    _snapshot = loaded;
            }
            return loaded;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async Task<Snapshot> LoadAsync(CancellationToken ct)
    {
        EngineInfo info = await _engine.GetInfoAsync(ct).ConfigureAwait(false);
        string? modelId = info.ImageTextModelId;
        if (string.IsNullOrWhiteSpace(modelId))
            return Snapshot.Empty(null);

        // Con el cerrojo del catálogo: el cierre de la colección libera las bases bajo él, y una
        // lectura sin cerrojo en el pool de hilos rompía SqliteConnection.Close (tarea 153).
        IReadOnlyDictionary<long, float[]> vectors;
        lock (CatalogGate.Lock)
            vectors = _session.Vectors.GetImageVectors(modelId);
        if (vectors.Count == 0)
            return Snapshot.Empty(modelId);

        int stride = 0;
        foreach (KeyValuePair<long, float[]> entry in vectors)
        {
            float[] vector = entry.Value;
            if (vector is null || vector.Length == 0)
            {
                throw new InvalidOperationException(
                    $"El modelo '{modelId}' tiene un vector de imagen vacío (foto {entry.Key}); vuelve a analizar el contenido.");
            }

            if (stride == 0)
                stride = vector.Length;
            else if (vector.Length != stride)
            {
                throw new InvalidOperationException(
                    $"Los vectores de imagen del modelo '{modelId}' tienen dimensiones distintas ({stride} y {vector.Length}); " +
                    "vuelve a analizar el contenido.");
            }
        }

        HashSet<long> present = LoadPresentPhotoIds();
        var kept = new List<KeyValuePair<long, float[]>>(vectors.Count);
        foreach (KeyValuePair<long, float[]> entry in vectors)
        {
            if (present.Contains(entry.Key))
                kept.Add(entry);
        }

        if (kept.Count == 0)
            return Snapshot.Empty(modelId);

        var matrix = new float[kept.Count * stride];
        var photoIds = new long[kept.Count];
        for (int row = 0; row < kept.Count; row++)
        {
            photoIds[row] = kept[row].Key;
            Array.Copy(kept[row].Value, 0, matrix, row * stride, stride);
        }

        return new Snapshot(modelId, matrix, photoIds, stride);
    }

    private HashSet<long> LoadPresentPhotoIds()
    {
        var ids = new HashSet<long>();
        lock (CatalogGate.Lock)
        {
            using var cmd = _session.Db.Catalog.Connection.CreateCommand();
            cmd.CommandText = "SELECT id FROM photos WHERE missing = 0;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    /// <summary>
    /// Vectoriza el banco de conceptos y calcula, por fila, su similitud media con el banco
    /// («hubness»). Se hace una sola vez por instantánea, la primera búsqueda que la necesita.
    /// </summary>
    private async Task<float[]> GetHubAsync(Snapshot snapshot, CancellationToken ct)
    {
        float[]? hub = snapshot.Hub;
        if (hub is not null)
            return hub;

        await _hubGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            hub = snapshot.Hub;
            if (hub is not null)
                return hub;

            string modelId = snapshot.ModelId!;
            int conceptCount = _options.ConceptBank.Count;
            var conceptVectors = new float[conceptCount][];
            for (int index = 0; index < conceptCount; index++)
            {
                // Directo al motor: el banco vive en la instantánea y no debe expulsar consultas de la caché.
                float[] vector = await _engine.TextVectorAsync(_options.ConceptBank[index], ct).ConfigureAwait(false);
                EnsureDimensions(modelId, vector, snapshot.Stride);
                conceptVectors[index] = vector;
            }

            int count = snapshot.Count;
            int stride = snapshot.Stride;
            var computed = new float[count];
            if (conceptCount > 0)
            {
                Parallel.For(0, count, row =>
                {
                    double sum = 0;
                    ReadOnlySpan<float> image = snapshot.Matrix.AsSpan(row * stride, stride);
                    foreach (float[] concept in conceptVectors)
                        sum += TensorPrimitives.Dot(image, concept);
                    computed[row] = (float)(sum / conceptCount);
                });
            }

            snapshot.Hub = computed;
            return computed;
        }
        finally
        {
            _hubGate.Release();
        }
    }

    /// <summary>Similitud corregida por «hubness», corte por puntuación típica (z) y orden descendente.</summary>
    private IReadOnlyList<ContentHit> RankByZScore(Snapshot snapshot, float[] query, float[] hub)
    {
        int count = snapshot.Count;
        int stride = snapshot.Stride;
        var scores = new float[count];
        Parallel.For(0, count, row =>
        {
            float dot = TensorPrimitives.Dot(query.AsSpan(0, stride), snapshot.Matrix.AsSpan(row * stride, stride));
            scores[row] = dot - hub[row];
        });

        // Con menos de dos filas o sin dispersión no hay corte posible: se devuelven todas.
        if (count < 2)
            return SortAndTrim(snapshot, scores, predicate: null);

        double mean = 0;
        foreach (float score in scores)
            mean += score;
        mean /= count;

        double squared = 0;
        foreach (float score in scores)
        {
            double delta = score - mean;
            squared += delta * delta;
        }

        double deviation = Math.Sqrt(squared / count);
        if (deviation <= 0)
            return SortAndTrim(snapshot, scores, predicate: null);

        double threshold = mean + _options.MinZScore * deviation;
        return SortAndTrim(snapshot, scores, row => scores[row] >= threshold);
    }

    private IReadOnlyList<ContentHit> SortAndTrim(Snapshot snapshot, float[] scores, Func<int, bool>? predicate)
    {
        var hits = new List<ContentHit>(scores.Length);
        for (int row = 0; row < scores.Length; row++)
        {
            if (predicate is null || predicate(row))
                hits.Add(new ContentHit(snapshot.PhotoIds[row], scores[row]));
        }

        hits.Sort(static (left, right) => right.Score.CompareTo(left.Score));
        if (hits.Count > _options.MaxResults)
            hits.RemoveRange(_options.MaxResults, hits.Count - _options.MaxResults);
        return hits;
    }

    /// <summary>«Más como esta»: corte relativo propio, sin corrección de hubness.</summary>
    private IReadOnlyList<ContentHit> RankByRelativeCutoff(Snapshot snapshot, float[] query, int excludedRow)
    {
        int count = snapshot.Count;
        int stride = snapshot.Stride;
        var scores = new float[count];
        Parallel.For(0, count, row =>
            scores[row] = TensorPrimitives.Dot(query.AsSpan(0, stride), snapshot.Matrix.AsSpan(row * stride, stride)));

        var passing = new List<ContentHit>(count);
        float best = float.NegativeInfinity;
        for (int row = 0; row < count; row++)
        {
            if (row == excludedRow)
                continue;
            float score = scores[row];
            passing.Add(new ContentHit(snapshot.PhotoIds[row], score));
            if (score > best)
                best = score;
        }

        if (passing.Count == 0)
            return Array.Empty<ContentHit>();

        // Si no hay ninguna similitud positiva, el corte relativo no tiene sentido: se conservan todos.
        double floor = best > 0 ? best * SimilarRelativeCutoff : double.NegativeInfinity;
        var hits = new List<ContentHit>(passing.Count);
        foreach (ContentHit hit in passing)
        {
            if (hit.Score >= floor)
                hits.Add(hit);
        }

        hits.Sort(static (left, right) => right.Score.CompareTo(left.Score));
        if (hits.Count > _options.MaxResults)
            hits.RemoveRange(_options.MaxResults, hits.Count - _options.MaxResults);
        return hits;
    }

    private static void EnsureDimensions(string modelId, float[] vector, int stride)
    {
        if (vector.Length != stride)
        {
            throw new InvalidOperationException(
                $"El motor devolvió un vector de texto de {vector.Length} dimensiones y los vectores de imagen " +
                $"del modelo '{modelId}' tienen {stride}. El motor y los vectores analizados no coinciden.");
        }
    }

    private static int RowOf(Snapshot snapshot, long photoId)
    {
        for (int row = 0; row < snapshot.Count; row++)
        {
            if (snapshot.PhotoIds[row] == photoId)
                return row;
        }
        return -1;
    }

    private async Task<float[]> GetTextVectorAsync(string modelId, string query, CancellationToken ct)
    {
        string key = modelId + CacheKeySeparator + query;
        lock (_cacheLock)
        {
            if (_textCache.TryGetValue(key, out float[]? cached))
            {
                _textCacheOrder.Remove(key);
                _textCacheOrder.AddLast(key);
                return cached;
            }
        }

        float[] vector = await _engine.TextVectorAsync(query, ct).ConfigureAwait(false);

        lock (_cacheLock)
        {
            if (!_textCache.ContainsKey(key))
            {
                if (_textCache.Count >= TextCacheCapacity)
                {
                    string oldest = _textCacheOrder.First!.Value;
                    _textCacheOrder.RemoveFirst();
                    _textCache.Remove(oldest);
                }
                _textCache[key] = vector;
                _textCacheOrder.AddLast(key);
            }
        }
        return vector;
    }

    /// <summary>Instantánea inmutable de los vectores de imagen indexados.</summary>
    private sealed class Snapshot
    {
        public Snapshot(string? modelId, float[] matrix, long[] photoIds, int stride)
        {
            ModelId = modelId;
            Matrix = matrix;
            PhotoIds = photoIds;
            Stride = stride;
            Count = photoIds.Length;
        }

        public string? ModelId { get; }

        public float[] Matrix { get; }

        public long[] PhotoIds { get; }

        public int Stride { get; }

        public int Count { get; }

        /// <summary>Similitud media de cada fila con el banco de conceptos; se calcula una vez.</summary>
        public float[]? Hub { get; set; }

        public static Snapshot Empty(string? modelId) =>
            new(modelId, Array.Empty<float>(), Array.Empty<long>(), 0);
    }
}
