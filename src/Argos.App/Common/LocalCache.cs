using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argos.App.Common;

/// <summary>Recuento de fotos y portadas (JPEG) que muestra la tarjeta de una colección en Inicio.</summary>
public sealed record HomePreview(int? PhotoCount, IReadOnlyList<byte[]> CoverJpegs, byte[]? CustomCoverJpeg = null);

/// <summary>Pantalla de llegada de una colección: fotos de la rejilla y foto de la vista previa.</summary>
public sealed record LandingSnapshot(IReadOnlyList<long> GridPhotoIds, long? PreviewPhotoId);

/// <summary>
/// Caché en disco local, por colección, de lo que la aplicación necesita para pintar al instante
/// la pantalla inicial y la de llegada. Vive en la máquina, nunca en la colección. Es prescindible:
/// un fallo de lectura devuelve null y uno de escritura se traza, sin impedir nada.
/// </summary>
public sealed class LocalCache
{
    /// <summary>Máximo de ids de foto de la rejilla que se guardan en la pantalla de llegada.</summary>
    public const int LandingGridLimit = 300;

    private const int KeyHexLength = 16;
    private const string HomeFileName = "home.json";
    private const string LandingFileName = "landing.json";
    private const string CoverFilePrefix = "cover-";
    private const string CoverFileExtension = ".jpg";
    private const string CustomCoverFileName = "custom.jpg";
    private const string TempExtension = ".tmp";

    private readonly string _root;

    /// <summary>Crea la caché sobre la carpeta raíz indicada (una subcarpeta por colección).</summary>
    public LocalCache(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("La carpeta raíz de la caché local no puede estar vacía.", nameof(root));

        _root = root;
    }

    /// <summary>Raíz por defecto: %LOCALAPPDATA%\Argos\cache.</summary>
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "cache");

    /// <summary>Datos de la tarjeta de Inicio guardados, o null si no hay o no se pueden leer.</summary>
    public HomePreview? ReadHomePreview(string collectionPath)
    {
        string dir = DirectoryOf(collectionPath);
        string file = Path.Combine(dir, HomeFileName);
        try
        {
            HomeFile? home = ReadJson<HomeFile>(file);
            if (home is null || home.Covers < 0)
                return Invalid(file, "contenido no válido");

            var covers = new List<byte[]>(home.Covers);
            for (int i = 0; i < home.Covers; i++)
                covers.Add(File.ReadAllBytes(CoverPath(dir, i)));

            byte[]? custom = home.Custom ? File.ReadAllBytes(Path.Combine(dir, CustomCoverFileName)) : null;
            return new HomePreview(home.PhotoCount, covers, custom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Invalid(file, ex.Message);
        }
    }

    /// <summary>Guarda los datos de la tarjeta de Inicio; si falla, lo traza y sigue.</summary>
    public void WriteHomePreview(string collectionPath, HomePreview preview)
    {
        if (preview is null)
            throw new ArgumentNullException(nameof(preview));

        string dir = DirectoryOf(collectionPath);
        try
        {
            Directory.CreateDirectory(dir);
            for (int i = 0; i < preview.CoverJpegs.Count; i++)
                WriteAtomic(CoverPath(dir, i), preview.CoverJpegs[i]);
            DeleteStaleCovers(dir, preview.CoverJpegs.Count);

            string customFile = Path.Combine(dir, CustomCoverFileName);
            if (preview.CustomCoverJpeg is { } custom)
                WriteAtomic(customFile, custom);
            else if (File.Exists(customFile))
                File.Delete(customFile);

            var home = new HomeFile(preview.PhotoCount, preview.CoverJpegs.Count, preview.CustomCoverJpeg is not null);
            WriteAtomic(Path.Combine(dir, HomeFileName), JsonSerializer.SerializeToUtf8Bytes(home));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo guardar la vista previa de Inicio en '{dir}': {ex.Message}");
        }
    }

    /// <summary>Descarta la vista previa guardada; la próxima lectura la vuelve a componer desde la colección.</summary>
    public void Invalidate(string collectionPath)
    {
        string dir = DirectoryOf(collectionPath);
        try
        {
            string home = Path.Combine(dir, HomeFileName);
            if (File.Exists(home))
                File.Delete(home);

            for (int i = 0; File.Exists(CoverPath(dir, i)); i++)
                File.Delete(CoverPath(dir, i));

            string custom = Path.Combine(dir, CustomCoverFileName);
            if (File.Exists(custom))
                File.Delete(custom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo descartar la vista previa de Inicio en '{dir}': {ex.Message}");
        }
    }

    /// <summary>Pantalla de llegada guardada, o null si no hay o no se puede leer.</summary>
    public LandingSnapshot? ReadLanding(string collectionPath)
    {
        string file = Path.Combine(DirectoryOf(collectionPath), LandingFileName);
        try
        {
            LandingFile? landing = ReadJson<LandingFile>(file);
            if (landing?.Grid is null)
                return Invalid<LandingSnapshot>(file, "contenido no válido");

            return new LandingSnapshot(landing.Grid, landing.Preview);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Invalid<LandingSnapshot>(file, ex.Message);
        }
    }

    /// <summary>Guarda la pantalla de llegada (con tope de <see cref="LandingGridLimit"/> fotos); si falla, lo traza.</summary>
    public void WriteLanding(string collectionPath, LandingSnapshot landing)
    {
        if (landing is null)
            throw new ArgumentNullException(nameof(landing));

        string dir = DirectoryOf(collectionPath);
        try
        {
            Directory.CreateDirectory(dir);
            var file = new LandingFile(landing.GridPhotoIds.Take(LandingGridLimit).ToArray(), landing.PreviewPhotoId);
            WriteAtomic(Path.Combine(dir, LandingFileName), JsonSerializer.SerializeToUtf8Bytes(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo guardar la pantalla de llegada en '{dir}': {ex.Message}");
        }
    }

    private string DirectoryOf(string collectionPath)
    {
        if (string.IsNullOrWhiteSpace(collectionPath))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionPath));

        string normalized = Path.GetFullPath(collectionPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Path.Combine(_root, Convert.ToHexString(hash)[..KeyHexLength]);
    }

    private static string CoverPath(string dir, int index) =>
        Path.Combine(dir, CoverFilePrefix + index + CoverFileExtension);

    private static void DeleteStaleCovers(string dir, int keep)
    {
        for (int i = keep; File.Exists(CoverPath(dir, i)); i++)
            File.Delete(CoverPath(dir, i));
    }

    private static void WriteAtomic(string path, byte[] content)
    {
        string temp = path + TempExtension;
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    private static T? ReadJson<T>(string file) where T : class =>
        JsonSerializer.Deserialize<T>(File.ReadAllBytes(file));

    private static T? Invalid<T>(string file, string reason) where T : class
    {
        Trace.TraceWarning($"No puedo usar la caché local '{file}': {reason}. Se ignora y se leerá de la colección.");
        return null;
    }

    private static HomePreview? Invalid(string file, string reason) => Invalid<HomePreview>(file, reason);

    private sealed record HomeFile(
        [property: JsonPropertyName("photoCount")] int? PhotoCount,
        [property: JsonPropertyName("covers")] int Covers,
        [property: JsonPropertyName("custom")] bool Custom = false);

    private sealed record LandingFile(
        [property: JsonPropertyName("grid")] long[]? Grid,
        [property: JsonPropertyName("preview")] long? Preview);
}
