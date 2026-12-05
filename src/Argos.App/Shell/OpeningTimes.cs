using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Argos.App.Shell;

/// <summary>
/// Duración medida de cada paso de la última apertura de cada colección, en
/// %LOCALAPPDATA%\Argos\opening-times.json. Sirve para que la barra de la pantalla de carga avance
/// al ritmo real de esa colección en este ordenador (tarea 145). Es una caché: si falta o no se
/// puede leer, la barra usa las duraciones por defecto.
/// </summary>
public sealed class OpeningTimes
{
    /// <summary>Ruta por defecto del fichero.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "opening-times.json");

    private readonly string _path;
    private Dictionary<string, Dictionary<OpeningStep, long>>? _entries;

    /// <summary>Crea el almacén sobre <paramref name="path"/>.</summary>
    public OpeningTimes(string path) => _path = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>Duración medida del paso en la última apertura de la colección, o null si no hay medida.</summary>
    public TimeSpan? Get(string rootPath, OpeningStep step) =>
        Load().TryGetValue(Key(rootPath), out var steps) && steps.TryGetValue(step, out long ms)
            ? TimeSpan.FromMilliseconds(ms)
            : null;

    /// <summary>Guarda las duraciones de una apertura completa (sustituye a las anteriores).</summary>
    public void Save(string rootPath, IReadOnlyDictionary<OpeningStep, TimeSpan> durations)
    {
        Load()[Key(rootPath)] = durations.ToDictionary(pair => pair.Key, pair => (long)pair.Value.TotalMilliseconds);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_entries));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo guardar los tiempos de apertura en «{_path}»: {ex.Message}. "
                + "La próxima barra de carga usará los tiempos por defecto.");
        }
    }

    private Dictionary<string, Dictionary<OpeningStep, long>> Load()
    {
        if (_entries is not null)
            return _entries;

        _entries = new(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_path))
            return _entries;

        try
        {
            var read = JsonSerializer.Deserialize<Dictionary<string, Dictionary<OpeningStep, long>>>(File.ReadAllText(_path));
            if (read is not null)
                _entries = new(read, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"No puedo leer los tiempos de apertura de «{_path}»: {ex.Message}. "
                + "Se usan los tiempos por defecto; el fichero se rehace en la próxima apertura.");
        }

        return _entries;
    }

    private static string Key(string rootPath) => Path.GetFullPath(rootPath).TrimEnd('\\', '/');
}
