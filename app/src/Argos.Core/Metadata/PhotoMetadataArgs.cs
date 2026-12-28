using System.Globalization;
using System.IO;
using System.Text;
using Argos.Core.Dates;
using Argos.Core.Export;
using Argos.Core.Model;

namespace Argos.Core.Metadata;

/// <summary>
/// Construye los argumentos de ExifTool que dejan en el fichero de una foto lo que el usuario
/// edita: fecha, estrellas, color, escoger, personas y lugar. No toca ninguna otra etiqueta.
/// </summary>
public static class PhotoMetadataArgs
{
    private static readonly HashSet<string> InsideExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".dng", ".heic", ".heif", ".tif", ".tiff", ".png",
    };

    private static readonly HashSet<string> SidecarExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".arw", ".cr2", ".cr3", ".nef", ".orf", ".raf", ".rw2", ".pef",
    };

    /// <summary>
    /// Argumentos completos (sin el ejecutable) para escribir el estado de la foto. Devuelve una
    /// lista vacía si el formato no admite escritura de metadatos.
    /// </summary>
    public static IReadOnlyList<string> Build(Photo photo, IReadOnlyList<(string Name, NormRect Rect)> regions,
        IReadOnlyList<string> placeLevels, string photoAbsolutePath)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(placeLevels);
        ArgumentNullException.ThrowIfNull(photoAbsolutePath);

        if (!IsWritable(photo.FileName))
            return Array.Empty<string>();

        bool sidecar = IsSidecar(photo.FileName);
        string target = sidecar ? SidecarPath(photoAbsolutePath) : photoAbsolutePath;

        var args = new List<string>
        {
            "-overwrite_original_in_place",
            "-P",
            "-charset", "filename=utf8",
            "-m",
            "-struct",
        };

        AddDate(args, photo.Taken, sidecar);

        args.Add("-xmp:Rating=" + Math.Clamp(photo.Rating, 0, 5).ToString(CultureInfo.InvariantCulture));
        args.Add(photo.Color == ColorLabel.None ? "-xmp:Label=" : "-xmp:Label=" + photo.Color);
        args.Add("-XMP-digiKam:ColorLabel=" + ((int)photo.Color).ToString(CultureInfo.InvariantCulture));
        args.Add("-XMP-digiKam:PickLabel=" + ((int)photo.Pick).ToString(CultureInfo.InvariantCulture));

        AddPeople(args, photo, regions);
        AddPlace(args, placeLevels);
        args.Add(target);
        return args;
    }

    /// <summary>Verdadero si el formato se escribe dentro del propio fichero o en un `.xmp` al lado.</summary>
    public static bool IsWritable(string fileName) => IsInside(fileName) || IsSidecar(fileName);

    /// <summary>Verdadero si el formato es un RAW propietario que se escribe en un `.xmp` al lado.</summary>
    public static bool IsSidecar(string fileName) => Matches(fileName, SidecarExtensions);

    /// <summary>Ruta del sidecar con el nombre que usa digiKam (`foto.ARW.xmp`).</summary>
    public static string SidecarPath(string photoAbsolutePath) => photoAbsolutePath + ".xmp";

    private static bool IsInside(string fileName) => Matches(fileName, InsideExtensions);

    private static bool Matches(string fileName, HashSet<string> extensions)
    {
        string extension = Path.GetExtension(fileName);
        return extension.Length > 0 && extensions.Contains(extension);
    }

    /// <summary>
    /// Escribe el lugar en los campos IPTC/XMP que leen digiKam y Lightroom. Los niveles que no
    /// existen se vacían para que quitar o acortar el lugar limpie la foto.
    /// </summary>
    private static void AddPlace(List<string> args, IReadOnlyList<string> placeLevels)
    {
        var tail = new List<string>();
        for (int index = 3; index < placeLevels.Count; index++)
            tail.Add(placeLevels[index]);

        args.Add("-XMP-photoshop:Country=" + (placeLevels.Count > 0 ? placeLevels[0] : string.Empty));
        args.Add("-XMP-photoshop:State=" + (placeLevels.Count > 1 ? placeLevels[1] : string.Empty));
        args.Add("-XMP-photoshop:City=" + (placeLevels.Count > 2 ? placeLevels[2] : string.Empty));
        args.Add("-XMP-iptcCore:Location=" + string.Join(" › ", tail));
    }

    private static void AddDate(List<string> args, string? taken, bool sidecar)
    {
        string value = FormatDate(taken);
        if (value.Length == 0)
            return;

        if (sidecar)
        {
            args.Add("-XMP-exif:DateTimeOriginal=" + value);
            args.Add("-XMP-xmp:CreateDate=" + value);
        }
        else
        {
            args.Add("-AllDates=" + value);
            args.Add("-XMP-photoshop:DateCreated=" + value);
        }
    }

    private static string FormatDate(string? taken)
    {
        if (string.IsNullOrWhiteSpace(taken))
            return string.Empty;

        if (EffectiveDate.FromTaken(taken) is { Precision: DatePrecision.Year } date)
            return string.Create(CultureInfo.InvariantCulture,
                $"{date.Year:0000}:01:01 00:00:00");

        return DateTime.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private static void AddPeople(List<string> args, Photo photo,
        IReadOnlyList<(string Name, NormRect Rect)> regions)
    {
        var rotated = new List<(string Name, NormRect Rect)>(regions.Count);
        foreach ((string name, NormRect rect) in regions)
            rotated.Add((name, ExportSupport.RotateRect(rect, photo.UserRotation)));

        args.Add("-XMP-mwg-rs:RegionInfo=");
        if (rotated.Count > 0)
        {
            (int width, int height) = ExportSupport.RotateDimensions(photo.Width, photo.Height, photo.UserRotation);
            args.Add("-XMP-mwg-rs:RegionInfo=" + BuildRegionValue(width, height, rotated));
        }

        var names = new List<string>();
        foreach ((string name, _) in rotated)
        {
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name);
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);

        args.Add("-XMP-iptcExt:PersonInImage=");
        foreach (string name in names)
            args.Add("-XMP-iptcExt:PersonInImage+=" + name);

        args.Add("-XMP-digiKam:TagsList=");
        foreach (string name in names)
            args.Add("-XMP-digiKam:TagsList+=People/" + name);
    }

    private static string BuildRegionValue(int width, int height, IReadOnlyList<(string Name, NormRect Rect)> regions)
    {
        var builder = new StringBuilder(128);
        builder.Append("{AppliedToDimensions={W=").Append(width.ToString(CultureInfo.InvariantCulture))
            .Append(",H=").Append(height.ToString(CultureInfo.InvariantCulture))
            .Append(",Unit=pixel},RegionList=[");

        for (int index = 0; index < regions.Count; index++)
        {
            (string name, NormRect rect) = regions[index];
            if (index > 0)
                builder.Append(',');

            double centerX = rect.X + rect.W / 2;
            double centerY = rect.Y + rect.H / 2;
            builder.Append("{Name=").Append(Escape(name))
                .Append(",Type=Face,Area={X=").Append(Number(centerX))
                .Append(",Y=").Append(Number(centerY))
                .Append(",W=").Append(Number(rect.W))
                .Append(",H=").Append(Number(rect.H))
                .Append(",Unit=normalized}}");
        }

        builder.Append("]}");
        return builder.ToString();
    }

    private static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char character in value)
        {
            if (character is '|' or ',' or '}' or ']' or '[' or '{')
                builder.Append('|');
            builder.Append(character);
        }
        return builder.ToString();
    }

    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
