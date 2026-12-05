using System;
using System.Globalization;

namespace Argos.Core.Model;

/// <summary>Conversión de fechas EXIF a ISO 8601.</summary>
public static class PhotoDate
{
    private const string ExifFormat = "yyyy:MM:dd HH:mm:ss";
    private const string IsoFormat = "yyyy-MM-ddTHH:mm:ss";

    /// <summary>Convierte "1989:08:11 13:00:00" en "1989-08-11T13:00:00"; null si está vacía o es inválida.</summary>
    public static string? FromExif(string? exifDateTime)
    {
        if (string.IsNullOrWhiteSpace(exifDateTime))
            return null;

        if (!DateTime.TryParseExact(exifDateTime.Trim(), ExifFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime parsed))
            return null;

        return parsed.ToString(IsoFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>Año de una fecha ISO tomada; null si no se puede interpretar.</summary>
    public static int? Year(string? isoTaken) => Parse(isoTaken)?.Year;

    private static DateTime? Parse(string? isoTaken)
    {
        if (string.IsNullOrWhiteSpace(isoTaken))
            return null;

        return DateTime.TryParse(isoTaken, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed
            : null;
    }
}
