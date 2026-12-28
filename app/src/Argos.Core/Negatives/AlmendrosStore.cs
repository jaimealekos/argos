using System.IO;
using System.Text;

namespace Argos.Core.Negatives;

/// <summary>
/// Acceso a la carpeta de datos de Almendros dentro de una colección
/// (<c>&lt;colección&gt;\_argos\almendros</c>). Las rutas relativas nunca pueden salir de ella.
/// Reproduce la semántica de <c>almacen.rs</c> del escritorio de Almendros.
/// </summary>
public sealed class AlmendrosStore
{
    /// <summary>Nombre del fichero de datos de Almendros.</summary>
    public const string DataFileName = "almendros.json";

    // Almendros escribe UTF-8 sin BOM: el BOM se colaría en la primera clave del JSON.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _root;

    /// <summary>Crea el almacén sobre la carpeta de datos.</summary>
    public AlmendrosStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("La carpeta de datos no puede estar vacía.", nameof(root));

        _root = Path.GetFullPath(root);
    }

    /// <summary>Carpeta de datos normalizada.</summary>
    public string Root => _root;

    /// <summary>Nombre de la carpeta de datos, para enseñarlo en la interfaz.</summary>
    public string Name
    {
        get
        {
            string trimmed = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? _root : name;
        }
    }

    /// <summary>
    /// Ruta absoluta de una relativa válida. Rechaza el vacío, las rutas absolutas, los segmentos
    /// vacíos, <c>.</c>, <c>..</c> y la barra invertida (se usa siempre <c>/</c>).
    /// </summary>
    public string Resolve(string relative)
    {
        if (string.IsNullOrEmpty(relative))
            throw new AlmendrosStoreException("La ruta relativa no puede estar vacía.");

        if (relative.StartsWith('/') || relative.StartsWith('\\') || relative.Contains(':'))
            throw new AlmendrosStoreException($"La ruta no puede ser absoluta: «{relative}».");

        string[] segments = relative.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0)
                throw new AlmendrosStoreException($"La ruta contiene segmentos vacíos: «{relative}».");
            if (segment is "." or "..")
                throw new AlmendrosStoreException($"La ruta contiene . o ..: «{relative}».");
            if (segment.Contains('\\'))
                throw new AlmendrosStoreException($"La ruta contiene barra invertida (usar /): «{relative}».");
        }

        string result = _root;
        foreach (string segment in segments)
            result = Path.Combine(result, segment);

        // Última barrera: aunque la validación por segmentos ya lo impide, la ruta final debe
        // quedar dentro de la carpeta de datos (misma protección que almacen.rs).
        string full = Path.GetFullPath(result);
        string prefix = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                        Path.DirectorySeparatorChar;
        if (!string.Equals(full, _root, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new AlmendrosStoreException($"La ruta se sale de la carpeta de datos: «{relative}».");
        }

        return full;
    }

    /// <summary>Indica si existe el archivo o la carpeta indicados.</summary>
    public bool Exists(string relative) => AlmendrosFileLock.Run(_root, () =>
    {
        string path = Resolve(relative);
        return File.Exists(path) || Directory.Exists(path);
    });

    /// <summary>Lee un archivo de texto UTF-8. El error incluye la ruta concreta.</summary>
    public string ReadText(string relative) => AlmendrosFileLock.Run(_root, () =>
    {
        string path = Resolve(relative);
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosStoreException($"No se puede leer «{path}»: {ex.Message}", ex);
        }
    });

    /// <summary>
    /// Escribe texto UTF-8 sin BOM con escritura atómica: temporal único en la misma carpeta y
    /// reemplazo. Crea las carpetas intermedias.
    /// </summary>
    public void WriteText(string relative, string text) => AlmendrosFileLock.Run(_root, () =>
    {
        string path = Resolve(relative);
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null)
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AlmendrosStoreException($"No se puede crear la carpeta «{directory}»: {ex.Message}", ex);
            }
        }

        string fileName = Path.GetFileName(path);
        string temp = Path.Combine(
            directory ?? _root, $"{fileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, text, Utf8NoBom);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            DeleteTemp(temp);
            throw new AlmendrosStoreException($"No se puede escribir en «{path}»: {ex.Message}", ex);
        }
    });

    /// <summary>Nombres (no rutas) de las entradas de la carpeta, ordenados. Si no existe, vacío.</summary>
    public IReadOnlyList<string> List(string relative) => AlmendrosFileLock.Run(_root, () =>
    {
        string path = Resolve(relative);
        if (!Directory.Exists(path))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateFileSystemEntries(path)
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosStoreException($"No se puede leer la carpeta «{path}»: {ex.Message}", ex);
        }
    });

    /// <summary>
    /// Borra un archivo. Si no existe da error, igual que <c>remove_file</c> de Rust; no es un
    /// borrado silencioso.
    /// </summary>
    public void DeleteFile(string relative) => AlmendrosFileLock.Run(_root, () =>
    {
        string path = Resolve(relative);
        if (!File.Exists(path))
            throw new AlmendrosStoreException($"No se puede borrar «{path}»: el archivo no existe.");

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AlmendrosStoreException($"No se puede borrar «{path}»: {ex.Message}", ex);
        }
    });

    private static void DeleteTemp(string temp)
    {
        try
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Es limpieza de un temporal: el error real ya se está informando.
            System.Diagnostics.Trace.TraceWarning($"No puedo borrar el temporal «{temp}»: {ex.Message}");
        }
    }
}

/// <summary>Error de acceso a la carpeta de datos de Almendros, con el texto que ve la página.</summary>
public sealed class AlmendrosStoreException : Exception
{
    /// <summary>Crea el error con su mensaje.</summary>
    public AlmendrosStoreException(string message) : base(message)
    {
    }

    /// <summary>Crea el error con su mensaje y la causa original.</summary>
    public AlmendrosStoreException(string message, Exception inner) : base(message, inner)
    {
    }
}
