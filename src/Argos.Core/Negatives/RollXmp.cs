using Argos.Core.Metadata;
using Argos.Core.Model;

namespace Argos.Core.Negatives;

/// <summary>
/// Argumentos de ExifTool para guardar en el XMP los datos de película de un carrete (propuesta 31).
/// Todo va al espacio propio <c>XMP-argos</c>, declarado en <c>tools/exiftool/argos.config</c>; no
/// se tocan las etiquetas estándar (<c>Model</c> es el escáner y <c>dc:Description</c> son notas).
/// </summary>
public static class RollXmp
{
    /// <summary>Nombre del fichero de configuración de ExifTool que declara el espacio propio.</summary>
    public const string ConfigFileName = "argos.config";

    /// <summary>
    /// Argumentos completos (sin el ejecutable) para escribir cámara, película y forzado. El
    /// fichero de configuración va en el proceso (primero en su línea de órdenes), no aquí: ExifTool
    /// ignora <c>-config</c> si llega dentro del fichero de órdenes de <c>-stay_open</c>. Devuelve
    /// una lista vacía si el formato no admite escritura de metadatos.
    /// </summary>
    public static IReadOnlyList<string> Build(Photo photo, RollLink roll, string photoAbsolutePath)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(roll);
        ArgumentNullException.ThrowIfNull(photoAbsolutePath);

        if (!PhotoMetadataArgs.IsWritable(photo.FileName))
            return Array.Empty<string>();

        bool sidecar = PhotoMetadataArgs.IsSidecar(photo.FileName);
        string target = sidecar ? PhotoMetadataArgs.SidecarPath(photoAbsolutePath) : photoAbsolutePath;

        var args = new List<string>
        {
            "-overwrite_original_in_place",
            "-P",
            "-charset", "filename=utf8",
            "-m",
        };

        AddTag(args, "Camera", roll.Camera);
        AddTag(args, "Film", roll.Film);
        AddTag(args, "FilmIso", roll.Iso);
        AddTag(args, "RollCode", roll.Code);

        args.Add(target);
        return args;
    }

    /// <summary>Argumentos que releen las etiquetas propias de un fichero ya escrito.</summary>
    public static IReadOnlyList<string> Read(string targetPath)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        return
        [
            "-m",
            "-j",
            "-XMP-argos:Camera",
            "-XMP-argos:Film",
            "-XMP-argos:FilmIso",
            "-XMP-argos:RollCode",
            targetPath,
        ];
    }

    private static void AddTag(List<string> args, string name, string? value)
    {
        args.Add("-XMP-argos:" + name + "=" + (value ?? string.Empty));
    }
}
