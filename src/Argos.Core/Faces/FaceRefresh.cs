using Argos.Core.Collections;

namespace Argos.Core.Faces;

/// <summary>
/// Recalcula la ayuda para etiquetar: primero sugiere persona con las caras confirmadas como
/// galería y después agrupa solo las que quedan sin sugerencia (tarea 46).
/// </summary>
public static class FaceRefresh
{
    /// <summary>Sugiere y agrupa las caras sin confirmar de la colección o de una carpeta.</summary>
    public static (SuggestionResult Suggestions, ClusterResult Clusters) Run(
        CollectionSession session, string modelId, string? folderRelPath = null, CancellationToken ct = default)
    {
        SuggestionResult suggestions = new FaceSuggester(session).Run(modelId, folderRelPath, ct);
        ClusterResult clusters = new FaceClusterService(session).Run(modelId, folderRelPath, ct);
        return (suggestions, clusters);
    }
}
