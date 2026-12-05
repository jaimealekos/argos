using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Faces;

/// <summary>Resumen de una pasada de sugerencias.</summary>
public sealed record SuggestionResult(int Suggested, int HighConfidence, TimeSpan Elapsed);

/// <summary>Sugiere una persona a cada cara sin confirmar a partir de las caras confirmadas.</summary>
public sealed class FaceSuggester
{
    private readonly CollectionSession _session;
    private readonly FaceOptions _options;

    /// <summary>Crea el sugeridor sobre una colección.</summary>
    public FaceSuggester(CollectionSession session, FaceOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _options = options ?? new FaceOptions();
    }

    /// <summary>Sugiere persona a las caras sin confirmar con vector del modelo.</summary>
    public SuggestionResult Run(string modelId, string? folderRelPath = null, CancellationToken ct = default)
    {
        if (modelId is null)
            throw new ArgumentNullException(nameof(modelId));
        var watch = Stopwatch.StartNew();

        // La carpeta limita las caras a sugerir; las confirmadas de referencia son de toda la colección.
        IReadOnlyList<FaceRow> confirmed = FaceQueries.Load(_session, FaceState.Confirmed, null, hasPerson: true);
        IReadOnlyList<FaceRow> unconfirmed = FaceQueries.Load(_session, FaceState.Unconfirmed, folderRelPath);

        var personOf = new Dictionary<long, long>(confirmed.Count);
        foreach (FaceRow row in confirmed)
        {
            if (row.PersonId is long personId)
                personOf[row.FaceId] = personId;
        }

        FaceIndex index = FaceIndex.Load(_session.Vectors, modelId, personOf.Keys.ToArray());
        IReadOnlyDictionary<long, float[]> vectors =
            FaceIndex.LoadVectors(_session.Vectors, modelId, unconfirmed.Select(row => row.FaceId).ToArray());

        var pending = new List<(FaceRow Face, float[] Vector)>(unconfirmed.Count);
        foreach (FaceRow face in unconfirmed)
        {
            if (vectors.TryGetValue(face.FaceId, out float[]? vector) && vector is not null)
                pending.Add((face, vector));
        }

        IReadOnlyList<IReadOnlyList<(long FaceId, float Similarity)>> neighborLists = index.Count == 0
            ? new IReadOnlyList<(long, float)>[pending.Count]
            : index.NearestBatch(pending.Select(item => item.Vector).ToArray(), _options.Neighbors);

        var suggestions = new List<FaceSuggestion>(pending.Count);
        int suggested = 0;
        int highConfidence = 0;
        for (int position = 0; position < pending.Count; position++)
        {
            ct.ThrowIfCancellationRequested();
            (long? winner, double? score) = Suggest(neighborLists[position], personOf);
            suggestions.Add(new FaceSuggestion(pending[position].Face.FaceId, winner, score));
            if (winner is not null)
            {
                suggested++;
                if (score >= _options.HighConfidence)
                    highConfidence++;
            }
        }

        if (suggestions.Count > 0)
            _session.Db.Catalog.SetSuggestions(suggestions);

        watch.Stop();
        return new SuggestionResult(suggested, highConfidence, watch.Elapsed);
    }

    private (long? Person, double? Score) Suggest(IReadOnlyList<(long FaceId, float Similarity)>? neighbors,
        IReadOnlyDictionary<long, long> personOf)
    {
        if (neighbors is null || neighbors.Count == 0)
            return (null, null);

        var totalByPerson = new Dictionary<long, double>();
        var bestByPerson = new Dictionary<long, double>();
        foreach ((long faceId, float similarity) in neighbors)
        {
            if (!personOf.TryGetValue(faceId, out long personId))
                continue;
            totalByPerson[personId] = totalByPerson.TryGetValue(personId, out double total) ? total + similarity : similarity;
            if (!bestByPerson.TryGetValue(personId, out double best) || similarity > best)
                bestByPerson[personId] = similarity;
        }

        long? winner = null;
        double bestSum = double.MinValue;
        foreach ((long personId, double total) in totalByPerson.OrderBy(pair => pair.Key))
        {
            if (bestByPerson[personId] < _options.SuggestThreshold)
                continue;
            if (total > bestSum)
            {
                bestSum = total;
                winner = personId;
            }
        }

        return winner is null ? (null, null) : (winner, bestByPerson[winner.Value]);
    }
}
