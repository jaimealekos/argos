namespace Argos.Core.Scanning;

/// <summary>
/// Cambios agrupados que ha visto <see cref="CollectionWatcher"/>. Las rutas son relativas a la
/// raíz de la colección y llevan '\'.
/// </summary>
public sealed record FolderChangeBatch(
    IReadOnlyList<string> ChangedFolders,
    IReadOnlyList<(string OldPath, string NewPath)> Renamed,
    IReadOnlyList<string> Deleted,
    bool Overflow)
{
    /// <summary>Lote de desbordamiento: solo cabe un escaneo completo.</summary>
    public static FolderChangeBatch OverflowOnly() =>
        new(Array.Empty<string>(), Array.Empty<(string, string)>(), Array.Empty<string>(), Overflow: true);
}
