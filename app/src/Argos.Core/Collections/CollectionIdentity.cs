using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argos.Core.Collections;

/// <summary>
/// Datos de la colección guardados con ella en <c>&lt;colección&gt;\_argos\collection.json</c>, para
/// que viajen al abrirla desde otro ordenador: el nombre y si es una colección de negativos.
/// La lectura y la escritura nunca fallan de cara al usuario: si el fichero no existe, está
/// corrupto o la carpeta no admite escritura, se sigue con los valores locales.
/// </summary>
public static class CollectionIdentity
{
    /// <summary>Nombre del fichero con los datos de la colección.</summary>
    public const string FileName = "collection.json";

    /// <summary>Ruta del fichero que guarda los datos de la colección.</summary>
    public static string FilePath(string collectionRoot) =>
        Path.Combine(collectionRoot, CollectionCover.ArgosFolderName, FileName);

    /// <summary>Nombre guardado en la colección, o null si no hay, está vacío o no se puede leer.</summary>
    public static string? ReadName(string collectionRoot)
    {
        CollectionFile? file = ReadFile(collectionRoot, out _);
        string? name = file?.Name?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>
    /// Indica si la colección está marcada como colección de negativos. Sin fichero, ilegible o con
    /// el campo ausente, devuelve false.
    /// </summary>
    public static bool ReadNegatives(string collectionRoot) =>
        ReadFile(collectionRoot, out _)?.Negatives ?? false;

    /// <summary>
    /// Guarda el nombre de forma atómica, conservando la marca de negativos. Devuelve false, sin
    /// lanzar, si la carpeta no admite escritura.
    /// </summary>
    public static bool TryWriteName(string collectionRoot, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("El nombre de la colección no puede estar vacío.", nameof(name));

        bool negatives = ReadNegatives(collectionRoot);
        return TryWriteFile(collectionRoot, new CollectionFile(name.Trim(), negatives));
    }

    /// <summary>
    /// Guarda la marca de colección de negativos de forma atómica, conservando el nombre. Devuelve
    /// false, sin lanzar, si la carpeta no admite escritura.
    /// </summary>
    public static bool TryWriteNegatives(string collectionRoot, bool negatives)
    {
        string? name = ReadName(collectionRoot);
        return TryWriteFile(collectionRoot, new CollectionFile(name, negatives));
    }

    private static CollectionFile? ReadFile(string collectionRoot, out string file)
    {
        string root = NormalizeRoot(collectionRoot);
        file = FilePath(root);
        if (!Directory.Exists(root))
            return null;

        try
        {
            if (!File.Exists(file))
                return null;

            return JsonSerializer.Deserialize<CollectionFile>(File.ReadAllBytes(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"No puedo leer los datos de la colección '{file}': {ex.Message}. Se usan los valores locales.");
            return null;
        }
    }

    private static bool TryWriteFile(string collectionRoot, CollectionFile data)
    {
        string root = NormalizeRoot(collectionRoot);
        string file = FilePath(root);
        string temp = file + ".tmp";
        try
        {
            if (!Directory.Exists(root))
            {
                Trace.TraceWarning($"No puedo guardar los datos en '{file}': la carpeta de la colección no existe.");
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning($"No puedo guardar los datos de la colección en '{file}': {ex.Message}.");
            DeleteTemp(temp);
            return false;
        }
    }

    private static void DeleteTemp(string temp)
    {
        try
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo borrar el temporal '{temp}': {ex.Message}.");
        }
    }

    private static string NormalizeRoot(string collectionRoot)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));

        return Path.GetFullPath(collectionRoot);
    }

    private sealed record CollectionFile(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("negatives")] bool Negatives);
}
