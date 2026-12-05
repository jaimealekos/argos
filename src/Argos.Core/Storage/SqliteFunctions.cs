using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Argos.Core.Dates;
using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>
/// Funciones SQL propias de Argos (`taken_year`, `folder_year` y `unaccent_lower`) que necesitan las
/// consultas de filtros. Se registran una sola vez por conexión, al abrirla: registrarlas con
/// sentencias activas en otro hilo devuelve SQLITE_BUSY.
/// </summary>
internal static class SqliteFunctions
{
    /// <summary>Registra las funciones en la conexión; debe llamarse antes de usarla.</summary>
    public static void Register(SqliteConnection connection)
    {
        // Los años se memorizan: hay pocas cadenas distintas por colección.
        var takenYears = new ConcurrentDictionary<string, int>();
        connection.CreateFunction<object?, object?>("taken_year", taken =>
        {
            if (taken is not string text)
                return null;
            int year = takenYears.GetOrAdd(text, static key => PhotoDate.Year(key) ?? 0);
            return year == 0 ? null : year;
        }, isDeterministic: true);

        var folderYears = new ConcurrentDictionary<string, int>();
        connection.CreateFunction<object?, object?>("folder_year", path =>
        {
            if (path is not string text)
                return null;
            int year = folderYears.GetOrAdd(text, static key => FolderYearOf(key) ?? 0);
            return year == 0 ? null : year;
        }, isDeterministic: true);

        // Mes efectivo como entero AAAAMM: fecha EXIF y, si falta, fecha de la carpeta (mes 0 si
        // el EXIF es de solo año o el nombre de la carpeta no trae mes). Null cuando no hay ninguna.
        connection.CreateFunction<object?, object?, object?>("effective_month", static (taken, path) =>
        {
            if (taken is string text && EffectiveDate.FromTaken(text) is { } date)
                return date.Year * 100 + date.Month;
            return path is string relPath ? FolderMonthKey(relPath) : null;
        }, isDeterministic: true);

        connection.CreateFunction<object?, object?>("unaccent_lower",
            static text => text is string value ? NormalizeText(value) : null, isDeterministic: true);
    }

    /// <summary>Minúsculas sin tildes, para comparar de forma insensible a mayúsculas y acentos.</summary>
    public static string NormalizeText(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    /// <summary>Año de la carpeta: primer segmento con fecha, desde el más profundo.</summary>
    private static int? FolderYearOf(string relPath)
    {
        string[] segments = relPath.Split('/');
        for (int index = segments.Length - 1; index >= 0; index--)
        {
            if (FolderDate.TryParse(segments[index]) is { } date)
                return date.Year;
        }
        return null;
    }

    /// <summary>Mes efectivo (AAAAMM) de la carpeta, desde el segmento con fecha más profundo.</summary>
    private static int? FolderMonthKey(string relPath)
    {
        string[] segments = relPath.Split('/');
        for (int index = segments.Length - 1; index >= 0; index--)
        {
            if (FolderDate.TryParse(segments[index]) is { } date)
                return date.Year * 100 + date.Month;
        }
        return null;
    }
}
