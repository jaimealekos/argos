using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Argos.Core.Negatives;

/// <summary>Renombrado de un código al importar la base de Almendros.</summary>
public sealed record AlmendrosRename(string OldCode, string NewCode);

/// <summary>Resumen de la importación para enseñarlo al usuario.</summary>
public sealed record AlmendrosImportResult(
    IReadOnlyList<AlmendrosRename> Renamed,
    IReadOnlyList<string> CarretesWithoutFolder,
    IReadOnlyList<string> AddedFolders);

/// <summary>
/// Importa una base de Almendros (por ejemplo <c>D:\NEGATIVOS\almendros.json</c>) en una colección.
/// El fichero de origen solo se lee. Después ajusta los códigos a las subcarpetas y sincroniza.
/// </summary>
public static partial class AlmendrosImport
{
    /// <summary>Importa la base y devuelve el resumen de cambios.</summary>
    public static AlmendrosImportResult Import(string sourcePath, string collectionRoot)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("La ruta del fichero de Almendros no puede estar vacía.", nameof(sourcePath));
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));

        string source = Path.GetFullPath(sourcePath);
        string root = Path.GetFullPath(collectionRoot);
        if (!File.Exists(source))
            throw new AlmendrosDataException($"No encuentro el fichero «{source}». Elige otro o empieza vacío.");

        // Se lee una sola vez y nunca se abre para escritura: el origen queda idéntico.
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosDataException(
                $"No puedo leer «{source}»: {ex.Message}. Comprueba que el archivo existe y que " +
                "tienes permiso para leerlo.", ex);
        }

        JsonObject document;
        try
        {
            document = AlmendrosDocument.Parse(bytes);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new AlmendrosDataException(
                $"El fichero «{source}» no es un JSON válido: {ex.Message}. Revisa el archivo o elige otro.", ex);
        }

        IReadOnlyList<string> folders = AlmendrosDocument.TopLevelFolders(root);
        var folderNames = new List<string>(folders);
        var renamed = new List<AlmendrosRename>();
        var existingCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonNode? node in AlmendrosDocument.Carretes(document))
        {
            if (node is JsonObject carrete && carrete["codigo"] is JsonValue value &&
                value.TryGetValue(out string? code) && !string.IsNullOrWhiteSpace(code))
            {
                existingCodes.Add(code.Trim());
            }
        }

        var renamedTo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? node in AlmendrosDocument.Carretes(document))
        {
            if (node is not JsonObject carrete || carrete["codigo"] is not JsonValue value ||
                !value.TryGetValue(out string? code) || string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            string trimmed = code.Trim();
            bool alreadyMatches = folderNames.Any(folder =>
                string.Equals(folder, trimmed, StringComparison.OrdinalIgnoreCase));
            if (alreadyMatches)
                continue;

            string? match = MatchByNumber(trimmed, folderNames);
            if (match is null || existingCodes.Contains(match) || !renamedTo.Add(match))
                continue;

            carrete["codigo"] = match;
            renamed.Add(new AlmendrosRename(trimmed, match));
        }

        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run(dataDirectory, () =>
        {
            AlmendrosDocument.WriteWithBackup(dataDirectory, document);
            AlmendrosSyncResult sync = AlmendrosSync.SyncFromFolders(root);
            return new AlmendrosImportResult(
                renamed,
                AlmendrosSync.ReadCarretesWithoutFolder(root),
                sync.AddedFolders);
        });
    }

    /// <summary>
    /// Busca una carpeta con el mismo prefijo y el mismo número, ignorando el relleno de ceros
    /// (<c>Yashica01</c> ↔ <c>Yashica001</c>). Devuelve null si no hay una única candidata.
    /// </summary>
    internal static string? MatchByNumber(string code, IReadOnlyList<string> folders)
    {
        Match codeMatch = NumberedName().Match(code);
        if (!codeMatch.Success)
            return null;

        string prefix = codeMatch.Groups[1].Value;
        if (!int.TryParse(codeMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return null;

        string? found = null;
        foreach (string folder in folders)
        {
            Match folderMatch = NumberedName().Match(folder);
            if (!folderMatch.Success ||
                !string.Equals(folderMatch.Groups[1].Value, prefix, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(folderMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int folderNumber) ||
                folderNumber != number)
            {
                continue;
            }

            if (found is not null)
                return null;
            found = folder;
        }

        return found;
    }

    [GeneratedRegex("^(.*?)([0-9]+)$")]
    private static partial Regex NumberedName();
}
