using System;
using System.Globalization;
using Argos.Core.Model;

namespace Argos.Core.Dates;

/// <summary>
/// Fecha efectiva de una foto y con qué precisión se conoce. Reúne en un solo sitio la regla que
/// ya usan la línea temporal, los filtros y el panel de datos: manda la fecha del EXIF y, si
/// falta, la del nombre de la carpeta con la precisión de esta.
/// </summary>
/// <remarks>
/// Convenio de la colección (decisión de diseño): un EXIF exactamente
/// <c>AAAA-01-01T00:00:00</c> (1 de enero a las 00:00:00) significa «solo se sabe el año» y se
/// trata con precisión de año (mes 0, día 0), igual que un nombre de carpeta «AAAA.00.00». Cualquier
/// otra fecha conserva la precisión de día. La decisión es no inventar detección de EXIF «falso»
/// (p. ej. el año de escaneo): esos EXIF se corrigen en los originales (tarea 35), Argos no los
/// detecta; una fecha de carpeta solo sustituye a un EXIF ausente o ilegible.
/// </remarks>
public readonly record struct EffectiveDate(int Year, int Month, int Day, DatePrecision Precision)
{
    /// <summary>
    /// Fecha efectiva de una foto: la de <paramref name="taken"/> (ISO 8601) si se puede
    /// interpretar; si no, la del segmento con fecha más profundo de <paramref name="folderPath"/>.
    /// Null cuando no hay ninguna.
    /// </summary>
    public static EffectiveDate? Resolve(string? taken, string? folderPath) =>
        FromTaken(taken) ?? FromFolder(folderPath);

    /// <summary>
    /// Interpreta la fecha EXIF (ISO 8601) con su precisión: 1 de enero a las 00:00:00 es «solo el
    /// año» (mes 0, día 0); cualquier otra fecha, precisión de día. Null si falta o no es válida.
    /// </summary>
    public static EffectiveDate? FromTaken(string? taken)
    {
        if (!TryParseTaken(taken, out DateTime parsed))
            return null;

        return parsed is { Month: 1, Day: 1 } && parsed.TimeOfDay == TimeSpan.Zero
            ? new EffectiveDate(parsed.Year, 0, 0, DatePrecision.Year)
            : new EffectiveDate(parsed.Year, parsed.Month, parsed.Day, DatePrecision.Day);
    }

    /// <summary>Interpreta la fecha EXIF en ISO 8601; false si falta o no es válida.</summary>
    public static bool TryParseTaken(string? taken, out DateTime dateTime)
    {
        dateTime = default;
        return !string.IsNullOrWhiteSpace(taken) &&
            DateTime.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out dateTime);
    }

    /// <summary>Fecha del segmento con fecha más profundo de la carpeta, o null si no hay ninguna.</summary>
    public static EffectiveDate? FromFolder(string? folderPath)
    {
        if (string.IsNullOrEmpty(folderPath))
            return null;

        string[] segments = folderPath.Split('/');
        for (int index = segments.Length - 1; index >= 0; index--)
        {
            if (FolderDate.TryParse(segments[index]) is { } folderDate)
                return new EffectiveDate(folderDate.Year, folderDate.Month, folderDate.Day, folderDate.Precision);
        }

        return null;
    }

    /// <summary>Texto para la interfaz, o null si no hay fecha.</summary>
    public string? ToText(CultureInfo culture) => DateText.Format(Precision, Year, Month, Day, culture);
}
