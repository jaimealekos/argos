namespace Argos.Core.Metadata;

/// <summary>
/// Exclusión compartida por todas las escrituras de metadatos de una colección: la cola de
/// <see cref="MetadataSync"/> y las escrituras directas (por ejemplo el XMP de los carretes) no
/// tocan el mismo fichero a la vez.
/// </summary>
internal static class MetadataWriteGate
{
    /// <summary>Un solo escritor de metadatos a la vez.</summary>
    public static readonly SemaphoreSlim Lock = new(1, 1);
}
