using System.Globalization;
using Argos.Core.Dates;

namespace Argos.Core.Model;

/// <summary>Fecha extraída del nombre de una carpeta, con su precisión.</summary>
public readonly record struct FolderDate(int Year, int Month, int Day, DatePrecision Precision)
{
    /// <summary>
    /// Reconoce el prefijo "YYYY.MM.DD" de un nombre de carpeta. Mes y día a 0
    /// rebajan la precisión; una fecha inválida devuelve null.
    /// </summary>
    public static FolderDate? TryParse(string folderName)
    {
        if (string.IsNullOrEmpty(folderName) || folderName.Length < 10)
            return null;
        if (folderName[4] != '.' || folderName[7] != '.')
            return null;
        // El prefijo "YYYY.MM.DD" debe terminar aquí: fin de cadena o carácter no dígito.
        if (folderName.Length > 10 && folderName[10] is >= '0' and <= '9')
            return null;
        if (!IsDigits(folderName, 0, 4) || !IsDigits(folderName, 5, 2) || !IsDigits(folderName, 8, 2))
            return null;

        int year = int.Parse(folderName.Substring(0, 4), CultureInfo.InvariantCulture);
        int month = int.Parse(folderName.Substring(5, 2), CultureInfo.InvariantCulture);
        int day = int.Parse(folderName.Substring(8, 2), CultureInfo.InvariantCulture);

        // El año también debe ser válido cuando el mes o el día son 0.
        if (year < 1 || month > 12)
            return null;

        if (day == 0)
        {
            DatePrecision precision = month == 0 ? DatePrecision.Year : DatePrecision.Month;
            return new FolderDate(year, month, day, precision);
        }

        if (month == 0)
            return null;
        if (day > System.DateTime.DaysInMonth(year, month))
            return null;

        return new FolderDate(year, month, day, DatePrecision.Day);
    }

    /// <summary>Clave de ordenación con ceros a la izquierda, por ejemplo "1992-02-00".</summary>
    public string SortKey => $"{Year:D4}-{Month:D2}-{Day:D2}";

    /// <summary>Texto para la interfaz según la precisión de la fecha.</summary>
    public string ToDisplay(CultureInfo culture) =>
        DateText.Format(Precision, Year, Month, Day, culture) ?? string.Empty;

    private static bool IsDigits(string text, int start, int count)
    {
        for (int i = start; i < start + count; i++)
        {
            // Solo dígitos ASCII: char.IsDigit acepta dígitos Unicode que int.Parse rechaza.
            if (text[i] is < '0' or > '9')
                return false;
        }
        return true;
    }
}
