using System.Globalization;
using System.Numerics.Tensors;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Faces;

/// <summary>Grupo de la mesa de agrupación.</summary>
public sealed record BoardGroup(string Key, BoardGroupKind Kind, long? PersonId, string Title, IReadOnlyList<BoardFace> Faces);

/// <summary>Tipo de grupo de la mesa: sugerencia, grupo sin nombre o sueltas.</summary>
public enum BoardGroupKind { Suggestion, Cluster, Loose }

/// <summary>Cara mostrada en la mesa, con su puntuación si la tiene.</summary>
public sealed record BoardFace(long FaceId, long PhotoId, double? Score);

/// <summary>Operaciones por lotes de la mesa de agrupación de caras.</summary>
public sealed class FaceBoard
{
    private readonly CollectionSession _session;

    /// <summary>Crea la mesa sobre una colección.</summary>
    public FaceBoard(CollectionSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Carga la mesa: sugerencias, grupos sin nombre y sueltas.</summary>
    public IReadOnlyList<BoardGroup> Load(string? folderRelPath = null)
    {
        IReadOnlyList<FaceRow> rows = FaceQueries.Load(_session, FaceState.Unconfirmed, folderRelPath);
        var groups = new List<BoardGroup>();

        Dictionary<long, string> people =
            _session.Db.Catalog.GetPeople().ToDictionary(person => person.Id, person => person.Name);

        foreach (var byPerson in rows.Where(row => row.SuggestedPersonId is not null)
                     .GroupBy(row => row.SuggestedPersonId!.Value)
                     .OrderBy(group => PersonName(people, group.Key), NaturalComparer.Instance))
        {
            var faces = byPerson
                .OrderByDescending(row => row.SuggestedScore ?? 0)
                .ThenBy(row => row.FaceId)
                .Select(row => new BoardFace(row.FaceId, row.PhotoId, row.SuggestedScore))
                .ToArray();
            groups.Add(new BoardGroup($"sug:{byPerson.Key}", BoardGroupKind.Suggestion, byPerson.Key,
                PersonName(people, byPerson.Key), faces));
        }

        string? modelId = _session.Db.Catalog.GetFaceAnalysisModel();
        foreach (var byCluster in rows.Where(row => row.ClusterId is not null && row.SuggestedPersonId is null)
                     .GroupBy(row => row.ClusterId!.Value)
                     .OrderByDescending(group => group.Count())
                     .ThenBy(group => group.Key))
        {
            IReadOnlyList<BoardFace> faces = OrderByCentroid(byCluster.ToArray(), modelId);
            groups.Add(new BoardGroup($"cluster:{byCluster.Key}", BoardGroupKind.Cluster, null,
                CountTitle(faces.Count), faces));
        }

        var loose = rows.Where(row => row.SuggestedPersonId is null && row.ClusterId is null)
            .OrderBy(row => row.FaceId)
            .Select(row => new BoardFace(row.FaceId, row.PhotoId, null))
            .ToArray();
        if (loose.Length > 0)
            groups.Add(new BoardGroup("loose", BoardGroupKind.Loose, null, "Sueltas", loose));

        return groups;
    }

    /// <summary>Crea la persona si no existe y confirma las caras con ese nombre. Un solo paso de deshacer.</summary>
    public void Name(IReadOnlyCollection<long> faceIds, string personName)
    {
        if (string.IsNullOrWhiteSpace(personName))
            throw new ArgumentException("El nombre de la persona no puede estar vacío.", nameof(personName));
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        if (faceIds.Count == 0)
            return;

        Catalog catalog = _session.Db.Catalog;
        long? existing = catalog.FindPersonByName(personName)?.Id;
        using (_session.Db.Undo.BeginGroup($"Nombrar {faceIds.Count} caras como {personName}"))
        {
            long personId = existing ?? catalog.CreatePerson(personName);
            catalog.AssignFaces(faceIds, personId);
        }
    }

    /// <summary>Asigna cada cara a la persona que tiene sugerida.</summary>
    public void Confirm(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        if (faceIds.Count == 0)
            return;

        IReadOnlyList<FaceRow> rows = FaceQueries.LoadByIds(_session, faceIds);
        using (_session.Db.Undo.BeginGroup($"Confirmar {faceIds.Count} caras"))
        {
            foreach (var byPerson in rows.Where(row => row.SuggestedPersonId is not null)
                         .GroupBy(row => row.SuggestedPersonId!.Value))
                _session.Db.Catalog.AssignFaces(byPerson.Select(row => row.FaceId).ToArray(), byPerson.Key);
        }
    }

    /// <summary>Quita la sugerencia y el grupo de las caras: vuelven a sueltas.</summary>
    public void Reject(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        long[] ids = faceIds.Distinct().ToArray();
        if (ids.Length == 0)
            return;

        IReadOnlyList<FaceRow> rows = FaceQueries.LoadByIds(_session, ids);
        var previousSuggestions = rows
            .Select(row => new FaceSuggestion(row.FaceId, row.SuggestedPersonId, row.SuggestedScore)).ToArray();
        var previousClusters = rows.ToDictionary(row => row.FaceId, row => row.ClusterId);
        var clearedSuggestions = rows.Select(row => new FaceSuggestion(row.FaceId, null, null)).ToArray();
        var clearedClusters = rows.ToDictionary(row => row.FaceId, _ => (long?)null);

        ApplySuggestionsAndClusters(clearedSuggestions, clearedClusters);
        _session.Db.Undo.Push($"Quitar sugerencia y grupo de {ids.Length} caras",
            () => ApplySuggestionsAndClusters(previousSuggestions, previousClusters),
            () => ApplySuggestionsAndClusters(clearedSuggestions, clearedClusters));
    }

    /// <summary>
    /// Saca las caras indicadas de su grupo (sugerencia o grupo sin nombre) y las deja como grupo
    /// propio. Un solo paso de deshacer.
    /// </summary>
    public void Separate(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        long[] ids = faceIds.Distinct().ToArray();
        if (ids.Length == 0)
            return;

        IReadOnlyList<FaceRow> rows = FaceQueries.LoadByIds(_session, ids);
        if (rows.Count == 0)
            return;

        long newCluster = NextFreeClusterId(ids);
        var clearedSuggestions = rows.Select(row => new FaceSuggestion(row.FaceId, null, null)).ToArray();
        var separatedClusters = ids.ToDictionary(id => id, _ => (long?)newCluster);
        var previousSuggestions = rows
            .Select(row => new FaceSuggestion(row.FaceId, row.SuggestedPersonId, row.SuggestedScore)).ToArray();
        var previousClusters = rows.ToDictionary(row => row.FaceId, row => row.ClusterId);

        ApplySuggestionsAndClusters(clearedSuggestions, separatedClusters);
        _session.Db.Undo.Push($"Separar {ids.Length} caras",
            () => ApplySuggestionsAndClusters(previousSuggestions, previousClusters),
            () => ApplySuggestionsAndClusters(clearedSuggestions, separatedClusters));
    }

    /// <summary>Une las caras indicadas a otra persona, confirmándolas. Un solo paso de deshacer.</summary>
    public void MergeIntoPerson(IReadOnlyCollection<long> faceIds, long personId)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        _session.Db.Catalog.AssignFaces(faceIds, personId);
    }

    /// <summary>Une las caras indicadas a otro grupo sin nombre. Un solo paso de deshacer.</summary>
    public void MergeIntoCluster(IReadOnlyCollection<long> faceIds, long targetClusterId)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        long[] ids = faceIds.Distinct().ToArray();
        if (ids.Length == 0)
            return;

        IReadOnlyList<FaceRow> rows = FaceQueries.LoadByIds(_session, ids);
        if (rows.Count == 0)
            return;

        var clearedSuggestions = rows.Select(row => new FaceSuggestion(row.FaceId, null, null)).ToArray();
        var mergedClusters = ids.ToDictionary(id => id, _ => (long?)targetClusterId);
        var previousSuggestions = rows
            .Select(row => new FaceSuggestion(row.FaceId, row.SuggestedPersonId, row.SuggestedScore)).ToArray();
        var previousClusters = rows.ToDictionary(row => row.FaceId, row => row.ClusterId);

        ApplySuggestionsAndClusters(clearedSuggestions, mergedClusters);
        _session.Db.Undo.Push($"Unir {ids.Length} caras con un grupo",
            () => ApplySuggestionsAndClusters(previousSuggestions, previousClusters),
            () => ApplySuggestionsAndClusters(clearedSuggestions, mergedClusters));
    }

    /// <summary>Marca las caras como ignoradas. Un solo paso de deshacer.</summary>
    public void Ignore(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        _session.Db.Catalog.IgnoreFaces(faceIds);
    }

    /// <summary>Confirma todas las sugerencias con puntuación mayor o igual que el valor; devuelve cuántas.</summary>
    public int ConfirmAllAbove(double score, string? folderRelPath = null)
    {
        EnsureWritable();
        IReadOnlyList<FaceRow> rows = FaceQueries.Load(_session, FaceState.Unconfirmed, folderRelPath)
            .Where(row => row.SuggestedPersonId is not null && row.SuggestedScore is not null && row.SuggestedScore >= score)
            .ToArray();
        if (rows.Count == 0)
            return 0;

        using (_session.Db.Undo.BeginGroup($"Confirmar {rows.Count} caras por encima de {score}"))
        {
            foreach (var byPerson in rows.GroupBy(row => row.SuggestedPersonId!.Value))
                _session.Db.Catalog.AssignFaces(byPerson.Select(row => row.FaceId).ToArray(), byPerson.Key);
        }
        return rows.Count;
    }

    private void ApplySuggestionsAndClusters(IReadOnlyCollection<FaceSuggestion> suggestions,
        IReadOnlyDictionary<long, long?> clusters)
    {
        _session.Db.Catalog.RunInTransaction(() =>
        {
            _session.Db.Catalog.SetSuggestions(suggestions);
            _session.Db.Catalog.SetClusters(clusters);
        });
    }

    /// <summary>
    /// Busca un identificador de grupo libre para las caras separadas: el menor de ellas, y si ese
    /// grupo aún tiene caras que no se separan, baja hasta encontrar uno que no comparta con otras.
    /// </summary>
    private long NextFreeClusterId(long[] separatedIds)
    {
        var selected = new HashSet<long>(separatedIds);
        long candidate = separatedIds.Min();
        while (true)
        {
            IReadOnlyList<Face> occupied = _session.Db.Catalog.GetFaces(new FaceQuery(ClusterId: candidate));
            if (!occupied.Any(face => !selected.Contains(face.Id)))
                return candidate;
            candidate--;
        }
    }

    private IReadOnlyList<BoardFace> OrderByCentroid(IReadOnlyList<FaceRow> rows, string? modelId)
    {
        if (modelId is null)
            return rows.OrderBy(row => row.FaceId).Select(row => new BoardFace(row.FaceId, row.PhotoId, null)).ToArray();

        IReadOnlyDictionary<long, float[]> vectors =
            FaceIndex.LoadVectors(_session.Vectors, modelId, rows.Select(row => row.FaceId).ToArray());
        if (vectors.Count == 0)
            return rows.OrderBy(row => row.FaceId).Select(row => new BoardFace(row.FaceId, row.PhotoId, null)).ToArray();

        int dimension = vectors.Values.First().Length;
        var normalized = new Dictionary<long, float[]>(vectors.Count);
        var centroid = new float[dimension];
        foreach ((long faceId, float[] raw) in vectors)
        {
            float[] unit = Normalize(raw, dimension);
            normalized[faceId] = unit;
            for (int index = 0; index < dimension; index++)
                centroid[index] += unit[index];
        }
        NormalizeInPlace(centroid);

        return rows
            .Select(row => new
            {
                Row = row,
                Score = normalized.TryGetValue(row.FaceId, out float[]? unit) ? (double?)TensorPrimitives.Dot(unit, centroid) : null,
            })
            .OrderByDescending(item => item.Score ?? double.MinValue)
            .ThenBy(item => item.Row.FaceId)
            .Select(item => new BoardFace(item.Row.FaceId, item.Row.PhotoId, item.Score))
            .ToArray();
    }

    private static float[] Normalize(float[] vector, int dimension)
    {
        var result = new float[dimension];
        double sum = 0;
        for (int index = 0; index < dimension && index < vector.Length; index++)
        {
            result[index] = vector[index];
            sum += (double)vector[index] * vector[index];
        }
        if (sum > 0)
        {
            float inverse = (float)(1.0 / Math.Sqrt(sum));
            for (int index = 0; index < dimension; index++)
                result[index] *= inverse;
        }
        return result;
    }

    private static void NormalizeInPlace(float[] vector)
    {
        double sum = 0;
        foreach (float value in vector)
            sum += (double)value * value;
        if (sum <= 0)
            return;
        float inverse = (float)(1.0 / Math.Sqrt(sum));
        for (int index = 0; index < vector.Length; index++)
            vector[index] *= inverse;
    }

    private static string PersonName(IReadOnlyDictionary<long, string> people, long personId) =>
        people.TryGetValue(personId, out string? name) ? name : personId.ToString(CultureInfo.InvariantCulture);

    private static string CountTitle(int count) => count == 1 ? "Grupo de 1 cara" : $"Grupo de {count} caras";

    private void EnsureWritable()
    {
        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "la colección se abrió en solo lectura");
    }
}
