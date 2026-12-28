using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argos.Core.Settings;

/// <summary>Lee y guarda los ajustes de usuario de Argos en un fichero JSON.</summary>
public sealed class AppSettingsStore
{
    private const double MinThumbnailSize = 96;
    private const double MaxThumbnailSize = 400;
    private const int MinPrefetchRequestsPerSecond = 1;
    private const int MaxPrefetchRequestsPerSecond = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;

    public AppSettingsStore(string filePath)
    {
        _filePath = filePath;
    }

    /// <summary>Ruta por defecto: %APPDATA%\Argos\settings.json.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Argos", "settings.json");

    /// <summary>Carga los ajustes; si el fichero no existe o está corrupto, devuelve valores por defecto.</summary>
    public AppSettings Load()
    {
        if (!File.Exists(_filePath))
            return new AppSettings();

        AppSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath), JsonOptions);
        }
        catch (JsonException ex)
        {
            var corruptPath = MoveToCorruptFile();
            Trace.TraceWarning($"Ajustes ilegibles en '{_filePath}': {ex.Message}. Fichero apartado en '{corruptPath}'. Se usan los valores por defecto.");
            return new AppSettings();
        }

        return Clamp(settings ?? new AppSettings());
    }

    /// <summary>Guarda los ajustes con escritura atómica: fichero temporal y reemplazo.</summary>
    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));

        if (File.Exists(_filePath))
            File.Replace(tempPath, _filePath, null);
        else
            File.Move(tempPath, _filePath);
    }

    /// <summary>
    /// Añade la colección al final de la lista o, si ya existe, actualiza su nombre y LastOpenedUtc sin
    /// moverla: la posición es el orden fijo elegido por el usuario.
    /// </summary>
    public AppSettings AddOrTouchCollection(AppSettings s, string path, string? name)
    {
        var normalized = Path.GetFullPath(path);
        var index = IndexOfCollection(s, normalized);
        var now = DateTime.UtcNow;
        var collections = new List<CollectionEntry>(s.Collections);

        if (index >= 0)
        {
            var existing = collections[index];
            collections[index] = existing with { Name = name ?? existing.Name, LastOpenedUtc = now };
        }
        else
        {
            collections.Add(new CollectionEntry(normalized, name ?? FolderName(normalized), now));
        }

        return s with { Collections = collections };
    }

    /// <summary>Mueve la colección a la posición indicada (0 = primera); si no está registrada, no cambia nada.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// La posición no corresponde a ninguna de las colecciones registradas.
    /// </exception>
    public AppSettings MoveCollection(AppSettings s, string path, int newIndex)
    {
        var normalized = Path.GetFullPath(path);
        var index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        if (newIndex < 0 || newIndex >= s.Collections.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(newIndex), newIndex,
                $"La posición debe estar entre 0 y {s.Collections.Count - 1}.");
        }

        if (newIndex == index)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        CollectionEntry entry = collections[index];
        collections.RemoveAt(index);
        collections.Insert(newIndex, entry);
        return s with { Collections = collections };
    }

    /// <summary>Entrada de la colección con esa ruta, o null si no está registrada.</summary>
    public CollectionEntry? FindCollection(AppSettings s, string path)
    {
        int index = IndexOfCollection(s, Path.GetFullPath(path));
        return index < 0 ? null : s.Collections[index];
    }

    /// <summary>Nombre visible de la colección: el de los ajustes o, si no hay, el de su carpeta.</summary>
    public string ResolveName(AppSettings s, string path)
    {
        string normalized = Path.GetFullPath(path);
        CollectionEntry? entry = FindCollection(s, normalized);
        return entry is not null && !string.IsNullOrWhiteSpace(entry.Name)
            ? entry.Name
            : FolderName(normalized);
    }

    /// <summary>
    /// Cambia el nombre de la colección sin moverla de sitio ni tocar su fecha. Si
    /// <paramref name="namePendingWrite"/> es true, el nombre aún no está escrito en la colección.
    /// </summary>
    public AppSettings RenameCollection(AppSettings s, string path, string name, bool namePendingWrite)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("El nombre de la colección no puede estar vacío.", nameof(name));

        string normalized = Path.GetFullPath(path);
        int index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections[index] = collections[index] with { Name = name.Trim(), NamePendingWrite = namePendingWrite };
        return s with { Collections = collections };
    }

    /// <summary>Marca si el nombre local de la colección está pendiente de escribir en ella.</summary>
    public AppSettings SetNamePendingWrite(AppSettings s, string path, bool pending)
    {
        string normalized = Path.GetFullPath(path);
        int index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections[index] = collections[index] with { NamePendingWrite = pending };
        return s with { Collections = collections };
    }

    /// <summary>Marca si la colección se abre en solo lectura en este ordenador.</summary>
    public AppSettings SetCollectionReadOnly(AppSettings s, string path, bool readOnly)
    {
        string normalized = Path.GetFullPath(path);
        int index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections[index] = collections[index] with { ReadOnly = readOnly };
        return s with { Collections = collections };
    }

    /// <summary>Guarda el estado de vista (ventana y divisores) de la colección abierta.</summary>
    public AppSettings SetCollectionView(AppSettings s, string path, CollectionView? view)
    {
        string normalized = Path.GetFullPath(path);
        int index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections[index] = collections[index] with { View = view };
        return s with { Collections = collections };
    }

    /// <summary>Guarda la ruta relativa de la última foto vista en la colección.</summary>
    public AppSettings SetCollectionLastPhoto(AppSettings s, string path, string? relPath)
    {
        string normalized = Path.GetFullPath(path);
        int index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections[index] = collections[index] with { LastPhotoRelPath = relPath };
        return s with { Collections = collections };
    }

    /// <summary>Quita la colección y limpia LastCollectionPath si apuntaba a ella.</summary>
    public AppSettings RemoveCollection(AppSettings s, string path)
    {
        var normalized = Path.GetFullPath(path);
        var index = IndexOfCollection(s, normalized);
        if (index < 0)
            return s;

        var collections = new List<CollectionEntry>(s.Collections);
        collections.RemoveAt(index);

        var last = s.LastCollectionPath;
        if (last is not null && string.Equals(Path.GetFullPath(last), normalized, StringComparison.OrdinalIgnoreCase))
            last = null;

        return s with { Collections = collections, LastCollectionPath = last };
    }

    private static int IndexOfCollection(AppSettings s, string normalizedPath)
    {
        for (var i = 0; i < s.Collections.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(s.Collections[i].Path), normalizedPath, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static string FolderName(string normalizedPath)
    {
        var trimmed = normalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(trimmed);
    }

    private static AppSettings Clamp(AppSettings s)
    {
        var size = Math.Clamp(s.ThumbnailSize, MinThumbnailSize, MaxThumbnailSize);
        var rate = Math.Clamp(s.MapPrefetchRequestsPerSecond, MinPrefetchRequestsPerSecond, MaxPrefetchRequestsPerSecond);
        var bands = s.MapPrefetchBands is { Count: > 0 } ? s.MapPrefetchBands : MapPrefetchBand.Defaults;
        return size == s.ThumbnailSize && rate == s.MapPrefetchRequestsPerSecond && ReferenceEquals(bands, s.MapPrefetchBands)
            ? s
            : s with { ThumbnailSize = size, MapPrefetchRequestsPerSecond = rate, MapPrefetchBands = bands };
    }

    private string MoveToCorruptFile()
    {
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var corruptPath = $"{_filePath}.corrupt-{stamp}";
        for (var suffix = 2; File.Exists(corruptPath); suffix++)
            corruptPath = $"{_filePath}.corrupt-{stamp}-{suffix}";
        File.Move(_filePath, corruptPath);
        return corruptPath;
    }
}
