namespace Argos.Core.Metadata;

/// <summary>
/// Reparación del bloque EXIF dañado que ExifTool se niega a reescribir (tarea 133). Hay JPEG de
/// iPhone con un SubIFD que apunta fuera del fichero («Bad SubIFD offset for
/// ProfileGainTableMap»): cualquier escritura falla. Reconstruir el bloque EXIF copiando sus
/// propias etiquetas lo deja sano sin tocar los píxeles; lo que apuntaba fuera se pierde porque
/// no existía.
/// </summary>
public static class ExifRepair
{
    private static readonly string[] RepairableMarkers =
    {
        "Bad SubIFD",
        "Bad offset for SubIFD",
        "Bad SubDirectory",
    };

    /// <summary>Indica si el motivo de ExifTool es un EXIF dañado que se puede reconstruir.</summary>
    public static bool IsRepairable(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return RepairableMarkers.Any(marker => reason.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Argumentos que reconstruyen el bloque EXIF del fichero con sus propias etiquetas.</summary>
    public static IReadOnlyList<string> BuildArgs(string absolutePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(absolutePath);
        return new[]
        {
            "-overwrite_original_in_place",
            "-P",
            "-charset", "filename=utf8",
            "-m",
            "-exif:all=",
            "-tagsfromfile", "@",
            "-exif:all",
            "-unsafe",
            absolutePath,
        };
    }
}
