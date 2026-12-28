using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Argos.Core.Collections;

namespace Argos.Core.Negatives;

/// <summary>
/// Lectura y escritura de <c>almendros.json</c> conservando su formato (objeto con
/// <c>app</c>, <c>version</c>, <c>porVersion</c>, <c>actualizado</c>, <c>ajustes</c>,
/// <c>camaras</c>, <c>camarasMod</c>, <c>carretes</c> y <c>papelera</c>).
/// </summary>
internal static class AlmendrosDocument
{
    internal const string BackupFolderName = "copias";

    internal static readonly string[] CarreteFields =
    [
        "codigo", "camara", "pelicula", "iso", "formato", "exposiciones", "estado", "flujo",
        "laboratorio", "pedido", "revelador", "dilucion", "tiempo", "temperatura",
        "carga", "fin", "revelado", "archivo", "escaneos", "notas",
    ];

    /// <summary>Ruta del fichero de datos dentro de la carpeta de Almendros de una colección.</summary>
    internal static string DataFilePath(string collectionRoot) =>
        Path.Combine(collectionRoot, CollectionCover.ArgosFolderName, "almendros", AlmendrosStore.DataFileName);

    /// <summary>Carga el fichero; lanza un error legible si no es JSON válido.</summary>
    internal static JsonObject LoadFile(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosDataException($"No se pudo leer «{path}»: {ex.Message}", ex);
        }

        try
        {
            return Parse(bytes);
        }
        catch (JsonException ex)
        {
            throw new AlmendrosDataException(
                $"El fichero «{path}» no es un JSON válido: {ex.Message}. Revisa el archivo o elige otro.", ex);
        }
    }

    /// <summary>Interpreta un JSON de Almendros, también el formato antiguo (solo un array de carretes).</summary>
    internal static JsonObject Parse(byte[] bytes)
    {
        JsonNode? node = JsonNode.Parse(bytes);
        JsonObject root;
        if (node is JsonArray array)
        {
            root = Empty();
            root["carretes"] = array.DeepClone();
        }
        else if (node is JsonObject obj)
        {
            root = obj;
        }
        else
        {
            throw new JsonException("se esperaba un objeto o un array de carretes");
        }

        EnsureBase(root);
        return root;
    }

    /// <summary>Estructura mínima que escribe Almendros.</summary>
    internal static JsonObject Empty() =>
        new()
        {
            ["app"] = "almendros",
            ["version"] = 2,
            ["porVersion"] = string.Empty,
            ["actualizado"] = string.Empty,
            ["ajustes"] = new JsonObject { ["flujo"] = "lab" },
            ["camaras"] = new JsonArray(),
            ["camarasMod"] = new JsonObject(),
            ["carretes"] = new JsonArray(),
            ["papelera"] = new JsonArray(),
        };

    /// <summary>Rellena las claves que falten sin pisar las que ya existen.</summary>
    internal static void EnsureBase(JsonObject root)
    {
        if (root["app"] is not JsonValue)
            root["app"] = "almendros";
        if (root["version"] is not JsonValue)
            root["version"] = 2;
        if (root["porVersion"] is not JsonValue)
            root["porVersion"] = string.Empty;
        if (root["actualizado"] is not JsonValue || string.IsNullOrWhiteSpace((string?)root["actualizado"]))
            root["actualizado"] = NowIso();
        if (root["ajustes"] is not JsonObject)
            root["ajustes"] = new JsonObject { ["flujo"] = "lab" };
        if (root["camaras"] is not JsonArray)
            root["camaras"] = new JsonArray();
        if (root["camarasMod"] is not JsonObject)
            root["camarasMod"] = new JsonObject();
        if (root["carretes"] is not JsonArray)
            root["carretes"] = new JsonArray();
        if (root["papelera"] is not JsonArray)
            root["papelera"] = new JsonArray();
    }

    internal static JsonArray Carretes(JsonObject root) => (JsonArray)root["carretes"]!;

    internal static JsonArray Cameras(JsonObject root) => (JsonArray)root["camaras"]!;

    internal static JsonObject CameraModifications(JsonObject root) => (JsonObject)root["camarasMod"]!;

    /// <summary>Fecha ISO con milisegundos, igual que <c>new Date().toISOString()</c>.</summary>
    internal static string NowIso() =>
        DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Identificador de carrete con el mismo aspecto que genera Almendros.</summary>
    internal static string NewId()
    {
        long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        Span<char> suffix = stackalloc char[5];
        for (int i = 0; i < suffix.Length; i++)
            suffix[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return "r" + ToBase36(stamp) + new string(suffix);
    }

    private static string ToBase36(long value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0)
            return "0";

        var builder = new StringBuilder();
        while (value > 0)
        {
            builder.Insert(0, digits[(int)(value % 36)]);
            value /= 36;
        }
        return builder.ToString();
    }

    /// <summary>Carrete nuevo con los campos que escribe el alta de Almendros, el resto vacíos.</summary>
    internal static JsonObject NewCarrete(string code, string camera)
    {
        var carrete = new JsonObject { ["id"] = NewId(), ["mod"] = NowIso() };
        foreach (string field in CarreteFields)
            carrete[field] = string.Empty;

        carrete["codigo"] = code;
        carrete["camara"] = camera;
        return carrete;
    }

    /// <summary>
    /// Cámara existente cuyo nombre es el prefijo de la carpeta seguido solo de cifras
    /// (<c>Yashica001</c> → <c>Yashica</c>). Si hay varias, gana la más larga.
    /// </summary>
    internal static string CameraForFolder(JsonObject root, string folder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? camera in Cameras(root))
        {
            if (camera is JsonValue value && value.TryGetValue(out string? name) &&
                !string.IsNullOrWhiteSpace(name))
            {
                names.Add(name.Trim());
            }
        }

        foreach (JsonNode? node in Carretes(root))
        {
            if (node is JsonObject carrete && carrete["camara"] is JsonValue value &&
                value.TryGetValue(out string? name) && !string.IsNullOrWhiteSpace(name))
            {
                names.Add(name.Trim());
            }
        }

        string best = string.Empty;
        foreach (string name in names)
        {
            if (name.Length >= folder.Length || !folder.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                continue;

            string rest = folder[name.Length..];
            if (rest.All(char.IsAsciiDigit) && name.Length > best.Length)
                best = name;
        }

        return best;
    }

    /// <summary>Añade la cámara a la lista si no está; sin tocar las que ya hay.</summary>
    internal static void AddCamera(JsonObject root, string camera, string stamp)
    {
        if (string.IsNullOrWhiteSpace(camera))
            return;

        JsonArray cameras = Cameras(root);
        bool present = cameras.Any(node => node is JsonValue value &&
            value.TryGetValue(out string? name) &&
            string.Equals(name, camera, StringComparison.OrdinalIgnoreCase));
        if (present)
            return;

        cameras.Add(camera);
        CameraModifications(root)[camera] = stamp;
        SortCameras(root);
    }

    private static void SortCameras(JsonObject root)
    {
        JsonArray cameras = Cameras(root);
        var names = cameras
            .Select(node => node is JsonValue value && value.TryGetValue(out string? name) ? name : null)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Create(new CultureInfo("es-ES"), ignoreCase: true))
            .ToList();

        cameras.Clear();
        foreach (string name in names)
            cameras.Add(name);
    }

    /// <summary>
    /// Escribe el mismo formato que <c>JSON.stringify(x, null, 1)</c>: UTF-8 sin BOM, sangría de
    /// un espacio, saltos <c>\n</c> y los acentos sin escapar.
    /// </summary>
    internal static void Save(string path, JsonObject root)
    {
        string directory = Path.GetDirectoryName(path) ?? Path.GetTempPath();
        AlmendrosFileLock.Run(directory, () =>
        {
            Directory.CreateDirectory(directory);
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
                {
                    Indented = true,
                    IndentCharacter = ' ',
                    IndentSize = 1,
                    NewLine = "\n",
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }))
                {
                    root.WriteTo(writer);
                }

                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning($"No puedo borrar el temporal «{temp}»: {cleanup.Message}");
                }

                throw new AlmendrosDataException($"No se pudo escribir «{path}»: {ex.Message}", ex);
            }
        });
    }

    /// <summary>Copia el estado anterior a <c>copias\almendros-AAAA-MM-DD.json</c> una vez al día.</summary>
    internal static void BackupBeforeWrite(string dataDirectory)
    {
        string source = Path.Combine(dataDirectory, AlmendrosStore.DataFileName);
        if (!File.Exists(source))
            return;

        string folder = Path.Combine(dataDirectory, BackupFolderName);
        string backup = Path.Combine(folder, $"almendros-{DateTime.UtcNow:yyyy-MM-dd}.json");
        if (File.Exists(backup))
            return;

        try
        {
            Directory.CreateDirectory(folder);
            File.Copy(source, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosDataException(
                $"No se pudo guardar la copia diaria en «{backup}»: {ex.Message}. No se ha tocado almendros.json.", ex);
        }
    }

    /// <summary>Hace la copia diaria y escribe el fichero de datos, todo bajo el mismo cerrojo.</summary>
    internal static void WriteWithBackup(string dataDirectory, JsonObject root)
    {
        AlmendrosFileLock.Run(dataDirectory, () =>
        {
            BackupBeforeWrite(dataDirectory);
            root["actualizado"] = NowIso();
            Save(Path.Combine(dataDirectory, AlmendrosStore.DataFileName), root);
        });
    }

    /// <summary>Subcarpetas de primer nivel de la colección; <c>_argos</c> no es un carrete.</summary>
    internal static IReadOnlyList<string> TopLevelFolders(string collectionRoot)
    {
        try
        {
            return Directory.EnumerateDirectories(collectionRoot)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !string.Equals(name, CollectionCover.ArgosFolderName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosDataException(
                $"No se pudieron leer las carpetas de «{collectionRoot}»: {ex.Message}. " +
                "Comprueba que el disco o la unidad de red están conectados.", ex);
        }
    }
}

/// <summary>Error legible al leer o escribir los datos de Almendros.</summary>
public sealed class AlmendrosDataException : Exception
{
    /// <summary>Crea el error con su mensaje.</summary>
    public AlmendrosDataException(string message) : base(message)
    {
    }

    /// <summary>Crea el error con su mensaje y la causa original.</summary>
    public AlmendrosDataException(string message, Exception inner) : base(message, inner)
    {
    }
}
