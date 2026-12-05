using System;
using System.Globalization;
using Argos.Core.Model;

namespace Argos.Core.Dates;

/// <summary>
/// Texto legible de una fecha según su precisión (docs/DISENO.md §3): «1 de enero de 1990»,
/// «enero de 1990» o «1990». El mes va en minúscula y el día sin cero delante.
/// </summary>
public static class DateText
{
    /// <summary>
    /// Formatea la fecha en la cultura indicada; devuelve null cuando no se conoce
    /// (<see cref="DatePrecision.Unknown"/>) o cuando los valores no forman una fecha válida.
    /// </summary>
    public static string? Format(DatePrecision precision, int year, int month, int day, CultureInfo culture)
    {
        if (culture is null)
            throw new ArgumentNullException(nameof(culture));

        return precision switch
        {
            DatePrecision.Day when IsValidDay(year, month, day) =>
                $"{day} de {MonthName(culture, month)} de {year}",
            DatePrecision.Month when IsValidMonth(month) && year >= 1 =>
                $"{MonthName(culture, month)} de {year}",
            DatePrecision.Year when year >= 1 =>
                year.ToString("D4", culture),
            _ => null,
        };
    }

    private static bool IsValidMonth(int month) => month is >= 1 and <= 12;

    private static bool IsValidDay(int year, int month, int day) =>
        year >= 1 && IsValidMonth(month) && day >= 1 && day <= DateTime.DaysInMonth(year, month);

    private static string MonthName(CultureInfo culture, int month) => culture.DateTimeFormat.MonthNames[month - 1];
}
