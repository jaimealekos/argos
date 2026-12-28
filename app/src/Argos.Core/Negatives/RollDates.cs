using Argos.Core.Dates;
using Argos.Core.Model;

namespace Argos.Core.Negatives;

/// <summary>Fecha escrita en la ficha de un carrete, con la precisión que se pudo leer.</summary>
public readonly record struct RollDate(int Year, int Month, int Day, DatePrecision Precision)
{
    /// <summary>
    /// Fecha ISO que se escribe en <c>photos.taken</c> con la precisión disponible; el año solo
    /// usa el convenio de la colección (1 de enero a las 00:00:00).
    /// </summary>
    public string ToTaken() => Precision switch
    {
        DatePrecision.Day => $"{Year:0000}-{Month:00}-{Day:00}T00:00:00",
        DatePrecision.Month => $"{Year:0000}-{Month:00}-01T00:00:00",
        DatePrecision.Year => $"{Year:0000}-01-01T00:00:00",
        _ => throw new InvalidOperationException("La fecha del carrete no tiene una precisión válida."),
    };
}

/// <summary>Identificador y fecha EXIF actual de una foto de la carpeta de un carrete.</summary>
public readonly record struct RollPhotoDate(long Id, string? Taken);

/// <summary>Fotos a las que se pondría la fecha del carrete y cuántas se quedan con fecha completa.</summary>
public sealed record RollDateSelection(IReadOnlyList<long> PhotoIds, int FullDateCount);

/// <summary>
/// Lee la fecha de un carrete y elige las fotos afectadas. Funciones puras: no tocan el catálogo
/// ni el disco; quien aplica la fecha llama después a <c>Catalog.SetTaken</c> con
/// <see cref="RollDate.ToTaken"/>.
/// </summary>
public static class RollDates
{
    /// <summary>
    /// Interpreta la fecha de la ficha del carrete. Formatos: <c>dd/mm/aa</c>, <c>dd/mm/aaaa</c>,
    /// <c>aaaa-mm-dd</c>, <c>mm/aaaa</c> y <c>aaaa</c>. Un año de dos cifras 00–29 es 2000+ y el
    /// resto 1900+. Devuelve null si el texto no es una de esas fechas.
    /// </summary>
    public static RollDate? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        string value = text.Trim();
        if (value.Contains('/'))
            return ParseSlashes(value);
        if (value.Contains('-'))
            return ParseDashes(value);
        return value.Length == 4 && TryReadDigits(value, out int year) && year >= 1
            ? new RollDate(year, 0, 0, DatePrecision.Year)
            : null;
    }

    /// <summary>
    /// Fecha del carrete: manda <paramref name="loaded"/> y, si no se puede leer, se usa
    /// <paramref name="finished"/>. Null si ninguna de las dos es legible.
    /// </summary>
    public static RollDate? TryParse(string? loaded, string? finished) =>
        TryParse(loaded) ?? TryParse(finished);

    /// <summary>
    /// Fotos afectadas: las que no tienen fecha legible o solo el año, y en este último caso solo
    /// si coincide con el año del carrete. Nunca una fecha completa, que se cuentan aparte.
    /// </summary>
    public static RollDateSelection Select(RollDate date, IReadOnlyList<RollPhotoDate> photos)
    {
        if (photos is null)
            throw new ArgumentNullException(nameof(photos));

        var ids = new List<long>();
        int fullDateCount = 0;
        foreach (RollPhotoDate photo in photos)
        {
            EffectiveDate? current = EffectiveDate.FromTaken(photo.Taken);
            if (current is null)
            {
                ids.Add(photo.Id);
            }
            else if (current.Value.Precision == DatePrecision.Year)
            {
                if (current.Value.Year == date.Year)
                    ids.Add(photo.Id);
            }
            else
            {
                fullDateCount++;
            }
        }

        return new RollDateSelection(ids.ToArray(), fullDateCount);
    }

    private static RollDate? ParseSlashes(string value)
    {
        string[] parts = value.Split('/');
        if (parts.Length == 3)
        {
            if (parts[0].Length != 2 || parts[1].Length != 2)
                return null;
            if (!TryReadDigits(parts[0], out int day) || !TryReadDigits(parts[1], out int month))
                return null;
            if (!TryReadYear(parts[2], out int year) || !IsValidDay(year, month, day))
                return null;
            return new RollDate(year, month, day, DatePrecision.Day);
        }

        if (parts.Length == 2)
        {
            if (parts[0].Length != 2 || parts[1].Length != 4)
                return null;
            if (!TryReadDigits(parts[0], out int month) || !TryReadDigits(parts[1], out int year))
                return null;
            if (year < 1 || month is < 1 or > 12)
                return null;
            return new RollDate(year, month, 0, DatePrecision.Month);
        }

        return null;
    }

    private static RollDate? ParseDashes(string value)
    {
        string[] parts = value.Split('-');
        if (parts.Length != 3 || parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2)
            return null;
        if (!TryReadDigits(parts[0], out int year) || !TryReadDigits(parts[1], out int month) ||
            !TryReadDigits(parts[2], out int day))
            return null;
        if (!IsValidDay(year, month, day))
            return null;
        return new RollDate(year, month, day, DatePrecision.Day);
    }

    /// <summary>Año de 2 cifras (00–29 → 2000+, resto → 1900+) o de 4 cifras.</summary>
    private static bool TryReadYear(string text, out int year)
    {
        year = 0;
        if (!TryReadDigits(text, out int digits))
            return false;

        if (text.Length == 2)
            year = digits <= 29 ? 2000 + digits : 1900 + digits;
        else if (text.Length == 4)
            year = digits;
        else
            return false;

        return year >= 1;
    }

    /// <summary>Lee una secuencia de dígitos ASCII; false si hay algún carácter que no lo es.</summary>
    private static bool TryReadDigits(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
            return false;

        foreach (char c in text)
        {
            if (c is < '0' or > '9')
                return false;
            value = value * 10 + (c - '0');
        }

        return true;
    }

    private static bool IsValidDay(int year, int month, int day) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 &&
        day <= DateTime.DaysInMonth(year, month);
}
