using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Model;

namespace Argos.Core.Faces;

/// <summary>Resumen de una pasada de agrupación.</summary>
public sealed record ClusterResult(int Clusters, int Singletons, TimeSpan Elapsed);

/// <summary>Agrupa las caras sin confirmar y sin sugerencia, y guarda el grupo en el catálogo.</summary>
public sealed class FaceClusterService
{
    private readonly CollectionSession _session;
    private readonly IFaceClusterer _clusterer;
    private readonly FaceOptions _options;

    /// <summary>Crea el servicio sobre una colección.</summary>
    public FaceClusterService(CollectionSession session, IFaceClusterer? clusterer = null, FaceOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _clusterer = clusterer ?? new ChineseWhispersClusterer();
        _options = options ?? new FaceOptions();
    }

    /// <summary>Agrupa las caras sin confirmar y sin sugerencia y guarda los grupos.</summary>
    public ClusterResult Run(string modelId, string? folderRelPath = null, CancellationToken ct = default)
    {
        if (modelId is null)
            throw new ArgumentNullException(nameof(modelId));
        var watch = Stopwatch.StartNew();

        IReadOnlyList<FaceRow> rows = FaceQueries.Load(_session, FaceState.Unconfirmed, folderRelPath);
        long[] targets = rows
            .Where(row => row.SuggestedPersonId is null)
            .Select(row => row.FaceId)
            .ToArray();

        IReadOnlyDictionary<long, long?> result = _clusterer.Cluster(
            FaceIndex.Load(_session.Vectors, modelId, targets), targets, _options, ct);

        var clusters = new Dictionary<long, long?>(targets.Length);
        var seen = new HashSet<long>();
        int clusterCount = 0;
        int singletons = 0;
        foreach (long faceId in targets)
        {
            long? clusterId = result.TryGetValue(faceId, out long? value) ? value : null;
            clusters[faceId] = clusterId;
            if (clusterId is long id)
            {
                if (seen.Add(id))
                    clusterCount++;
            }
            else
            {
                singletons++;
            }
        }

        // Una cara que ha pasado a tener persona sugerida sale de su grupo de desconocidas.
        foreach (FaceRow row in rows)
        {
            if (row.SuggestedPersonId is not null && row.ClusterId is not null)
                clusters[row.FaceId] = null;
        }

        _session.Db.Catalog.SetClusters(clusters);
        watch.Stop();
        return new ClusterResult(clusterCount, singletons, watch.Elapsed);
    }
}
