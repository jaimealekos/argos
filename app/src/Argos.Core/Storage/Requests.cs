using Argos.Core.Model;

namespace Argos.Core.Storage;

/// <summary>Datos de una foto nueva que inserta el escáner.</summary>
public sealed record NewPhoto(long FolderId, string FileName, string RelPath, long Size, long MtimeUtc, string ContentHash,
    int Width, int Height, int Orientation, string? Taken);

/// <summary>Datos de fichero que se actualizan al reescanear una foto.</summary>
public sealed record PhotoFileInfo(long Size, long MtimeUtc, string ContentHash, int Width, int Height, int Orientation, string? Taken);

/// <summary>Datos de una cara nueva detectada, importada o dibujada a mano.</summary>
public sealed record NewFace(long PhotoId, NormRect Rect, long? PersonId, FaceState State, FaceSource Source, double? DetScore);

/// <summary>Sugerencia de persona para una cara.</summary>
public sealed record FaceSuggestion(long FaceId, long? PersonId, double? Score);

/// <summary>Filtro de consulta de caras; los campos a null no filtran.</summary>
public sealed record FaceQuery(FaceState? State = null, long? PersonId = null, bool? HasPerson = null,
    IReadOnlyCollection<long>? PhotoIds = null, long? ClusterId = null, long? SuggestedPersonId = null);
