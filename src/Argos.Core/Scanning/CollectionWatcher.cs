using System.Diagnostics;
using System.IO;
using Argos.Core.Model;

namespace Argos.Core.Scanning;

/// <summary>
/// Vigila los cambios de una colección con un único <see cref="FileSystemWatcher"/> y los agrupa
/// durante un periodo de calma antes de avisar. No recorre nada hasta que llega un aviso y no
/// guarda más que las rutas pendientes del lote en curso.
/// </summary>
public sealed class CollectionWatcher : IDisposable
{
    private static readonly TimeSpan DefaultQuietPeriod = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private const int BufferSize = 64 * 1024;
    private const string IgnoredRootFolder = "_argos";

    private readonly string _root;
    private readonly TimeSpan _quietPeriod;
    private readonly object _lock = new();

    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _renames = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private Timer? _quietTimer;
    private Timer? _retryTimer;
    private bool _started;
    private bool _disposed;
    private bool _overflow;
    private bool _failureReported;

    /// <summary>Vigila la colección esperando el periodo de calma indicado antes de avisar.</summary>
    public CollectionWatcher(string collectionRoot, TimeSpan quietPeriod)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (quietPeriod <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(quietPeriod), quietPeriod,
                "El periodo de calma tiene que ser mayor que cero.");

        _root = Path.GetFullPath(collectionRoot);
        _quietPeriod = quietPeriod;
    }

    /// <summary>Vigila la colección con el periodo de calma por defecto (1 segundo).</summary>
    public CollectionWatcher(string collectionRoot)
        : this(collectionRoot, DefaultQuietPeriod)
    {
    }

    /// <summary>Se lanza en un hilo de fondo con cada lote. Nunca con un lote vacío.</summary>
    public event EventHandler<FolderChangeBatch>? Changed;

    /// <summary>
    /// Error del vigilante (red caída, carpeta borrada): se informa una vez y se intenta reanudar
    /// cada 30 segundos mientras siga vivo.
    /// </summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Empieza a vigilar. Llamarlo más de una vez no hace nada.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started || _disposed)
                return;

            _started = true;
            _quietTimer = new Timer(_ => Emit(), null, Timeout.Infinite, Timeout.Infinite);
            _retryTimer = new Timer(_ => Retry(), null, Timeout.Infinite, Timeout.Infinite);
        }

        try
        {
            StartWatcher();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ReportFailure(ex);
            ScheduleRetry();
        }
    }

    /// <summary>Pruebas: inyecta un error como el que lanzaría el <see cref="FileSystemWatcher"/>.</summary>
    internal void SimulateErrorForTest(Exception error) => OnError(error);

    private void StartWatcher()
    {
        lock (_lock)
        {
            if (_disposed)
                return;

            _watcher?.Dispose();
            var watcher = new FileSystemWatcher(_root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName
                    | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = BufferSize,
                Filter = "*",
            };
            watcher.Created += (_, e) => OnEntry(e.FullPath, deleted: false, created: true);
            watcher.Changed += (_, e) => OnEntry(e.FullPath, deleted: false, created: false);
            watcher.Deleted += (_, e) => OnEntry(e.FullPath, deleted: true, created: false);
            watcher.Renamed += (_, e) => OnRenamed(e.OldFullPath, e.FullPath);
            watcher.Error += (_, e) => OnError(e.GetException());
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _failureReported = false;
        }
    }

    private void OnEntry(string fullPath, bool deleted, bool created)
    {
        if (!TryRelative(fullPath, out string relative) || IsIgnored(relative))
            return;

        lock (_lock)
        {
            if (_disposed || _overflow)
                return;

            if (deleted)
                AddDeletion(relative);
            else if (Directory.Exists(fullPath))
            {
                // El cambio de fecha de una carpeta solo acompaña a un fichero suyo: esos avisos
                // ya traen la carpeta, así que no se ensucia el lote con uno por cada temporal.
                if (created)
                {
                    _folders.Add(relative);
                    AddChanged(relative);
                }
            }
            else
                AddChanged(Parent(relative));

            ScheduleQuiet();
        }
    }

    private void OnRenamed(string oldFullPath, string newFullPath)
    {
        if (!TryRelative(oldFullPath, out string oldRelative)
            || !TryRelative(newFullPath, out string newRelative)
            || IsIgnored(newRelative))
            return;

        lock (_lock)
        {
            if (_disposed || _overflow)
                return;

            // Desde un nombre ignorado (temporal) a uno normal: para Argos es una creación.
            if (IsIgnored(oldRelative))
            {
                if (Directory.Exists(newFullPath))
                {
                    _folders.Add(newRelative);
                    AddChanged(newRelative);
                }
                else
                    AddChanged(Parent(newRelative));
                ScheduleQuiet();
                return;
            }

            if (Directory.Exists(newFullPath))
                AddRenamed(oldRelative, newRelative);
            else
            {
                AddChanged(Parent(oldRelative));
                AddChanged(Parent(newRelative));
            }

            ScheduleQuiet();
        }
    }

    /// <summary>
    /// Un aviso de borrado no dice si era fichero o carpeta. Se decide así: si el vigilante lo
    /// vio como carpeta o algo colgaba de él, es carpeta; si su nombre tiene extensión de foto
    /// conocida, es un fichero; sin extensión, carpeta; con otra extensión, fichero. Así un
    /// `.jpg` suelto va a su carpeta y no se da de baja una carpeta que no existe.
    /// </summary>
    private void AddDeletion(string relative)
    {
        if (WasFolder(relative))
            AddDeleted(relative);
        else
            AddChanged(Parent(relative));
    }

    private bool WasFolder(string relative)
    {
        if (_folders.Contains(relative) || HasPendingUnder(relative))
            return true;
        string name = LastSegment(relative);
        if (MediaFormats.IsImage(name))
            return false;
        return Path.GetExtension(name).Length == 0;
    }

    private bool HasPendingUnder(string relative)
    {
        if (_changed.Any(path => IsUnder(path, relative))
            || _deleted.Any(path => IsUnder(path, relative))
            || _folders.Any(path => IsUnder(path, relative)))
            return true;
        return _renames.Keys.Any(path => IsUnder(path, relative))
            || _renames.Values.Any(path => IsUnder(path, relative));
    }

    private void AddChanged(string relative)
    {
        // La carpeta borrada y recreada en el mismo lote existe: vuelve como cambio.
        if (_deleted.Remove(relative))
        {
            _changed.Add(relative);
            return;
        }

        if (relative.Length > 0 && IsUnderAnyDeleted(relative))
            return;
        _changed.Add(relative);
    }

    private void AddDeleted(string relative)
    {
        if (relative.Length == 0)
            return;

        // Se borra la carpeta y lo que colgaba de ella: solo queda la de arriba.
        _deleted.RemoveWhere(path => IsSameOrUnder(path, relative));
        _deleted.Add(relative);
        _changed.RemoveWhere(path => IsSameOrUnder(path, relative));
        _folders.RemoveWhere(path => IsSameOrUnder(path, relative));
        foreach (string key in _renames.Keys.ToArray())
        {
            if (IsSameOrUnder(key, relative) || IsSameOrUnder(_renames[key], relative))
                _renames.Remove(key);
        }
    }

    private void AddRenamed(string oldRelative, string newRelative)
    {
        RemapUnder(oldRelative, newRelative);
        _folders.Add(newRelative);
        if (!string.Equals(oldRelative, newRelative, StringComparison.OrdinalIgnoreCase))
            _renames[oldRelative] = newRelative;
    }

    private bool IsUnderAnyDeleted(string relative)
    {
        foreach (string deleted in _deleted)
        {
            if (IsSameOrUnder(relative, deleted))
                return true;
        }
        return false;
    }

    /// <summary>Las rutas pendientes bajo <paramref name="oldPrefix"/> pasan a colgar de su nueva ruta.</summary>
    private void RemapUnder(string oldPrefix, string newPrefix)
    {
        Remap(_changed, oldPrefix, newPrefix);
        Remap(_deleted, oldPrefix, newPrefix);
        Remap(_folders, oldPrefix, newPrefix);
    }

    private static void Remap(HashSet<string> paths, string oldPrefix, string newPrefix)
    {
        var moved = new List<string>();
        foreach (string path in paths)
        {
            if (IsSameOrUnder(path, oldPrefix))
                moved.Add(newPrefix + path[oldPrefix.Length..]);
        }
        if (moved.Count == 0)
            return;

        foreach (string path in paths.Where(path => IsSameOrUnder(path, oldPrefix)).ToArray())
            paths.Remove(path);
        foreach (string path in moved)
            paths.Add(path);
    }

    private void ScheduleQuiet()
    {
        _quietTimer?.Change(_quietPeriod, Timeout.InfiniteTimeSpan);
    }

    private void Emit()
    {
        FolderChangeBatch? batch = null;
        lock (_lock)
        {
            if (_disposed || (!_overflow && _changed.Count == 0 && _deleted.Count == 0 && _renames.Count == 0))
                return;

            if (_overflow)
            {
                _overflow = false;
                _changed.Clear();
                _deleted.Clear();
                _renames.Clear();
                batch = FolderChangeBatch.OverflowOnly();
            }
            else
            {
                batch = BuildBatch();
                _changed.Clear();
                _deleted.Clear();
                _renames.Clear();
            }
        }

        if (batch is null)
            return;

        lock (_lock)
        {
            if (_disposed)
                return;
        }
        Raise(Changed, batch);
    }

    private FolderChangeBatch BuildBatch()
    {
        string[] changed = _changed
            .Where(path => !IsUnderAnyDeleted(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        string[] deleted = _deleted
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        (string OldPath, string NewPath)[] renamed = ResolveRenames();
        return new FolderChangeBatch(changed, renamed, deleted, Overflow: false);
    }

    /// <summary>Reduce las cadenas A→B, B→C a A→C y quita las paradas intermedias.</summary>
    private (string OldPath, string NewPath)[] ResolveRenames()
    {
        var intermediates = new HashSet<string>(_renames.Values, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string oldPath, string next) in _renames)
        {
            string current = next;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { oldPath };
            while (_renames.TryGetValue(current, out string? following) && seen.Add(following))
                current = following;

            if (string.Equals(oldPath, current, StringComparison.OrdinalIgnoreCase))
                continue;
            resolved[oldPath] = current;
        }

        return resolved
            .Where(pair => !intermediates.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (pair.Key, pair.Value))
            .ToArray();
    }

    private void OnError(Exception error)
    {
        bool overflow = error is InternalBufferOverflowException;
        bool report;
        lock (_lock)
        {
            if (_disposed)
                return;

            if (overflow)
            {
                _overflow = true;
                _changed.Clear();
                _deleted.Clear();
                _renames.Clear();
                ScheduleQuiet();
                return;
            }

            report = !_failureReported;
            _failureReported = true;
        }

        if (report)
            ReportFailure(error);
        ScheduleRetry();
    }

    private void ReportFailure(Exception error)
    {
        var exception = new IOException(
            $"Argos ha dejado de vigilar los cambios de {_root}: {error.Message}. " +
            "Lo reintentará cada 30 segundos; mientras, pulsa Escanear para ver lo nuevo.",
            error);
        Raise(Failed, exception);
    }

    private void ScheduleRetry()
    {
        lock (_lock)
        {
            if (!_disposed)
                _retryTimer?.Change(RetryDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Retry()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
        }

        try
        {
            StartWatcher();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Sigue sin poder vigilar: se vuelve a intentar en 30 s sin repetir el aviso.
            Trace.TraceWarning($"Todavía no puedo vigilar '{_root}': {ex.Message}");
            ScheduleRetry();
        }
    }

    private void Raise<T>(EventHandler<T>? handler, T value)
    {
        if (handler is null)
            return;

        foreach (EventHandler<T> subscriber in handler.GetInvocationList().Cast<EventHandler<T>>())
        {
            try
            {
                subscriber(this, value);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Un suscriptor del vigilante falló: {ex.Message}");
                ReportSubscriberFailure(ex);
            }
        }
    }

    /// <summary>Avisa del fallo de un suscriptor por `Failed`, sin volver a caer en el mismo suscriptor.</summary>
    private void ReportSubscriberFailure(Exception error)
    {
        EventHandler<Exception>? handler = Failed;
        if (handler is null)
            return;

        var exception = new InvalidOperationException(
            $"Un aviso de cambios de {_root} falló: {error.Message}. " +
            "Pulsa Escanear para ver lo nuevo.", error);
        foreach (EventHandler<Exception> subscriber in handler.GetInvocationList().Cast<EventHandler<Exception>>())
        {
            try
            {
                subscriber(this, exception);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Un suscriptor de Failed del vigilante falló: {ex.Message}");
            }
        }
    }

    private bool TryRelative(string fullPath, out string relative)
    {
        try
        {
            relative = RelPath.FromAbsolute(_root, fullPath).Replace('/', '\\');
            return true;
        }
        catch (ArgumentException)
        {
            relative = string.Empty;
            return false;
        }
    }

    private static string Parent(string relative)
    {
        int slash = relative.LastIndexOf('\\');
        return slash < 0 ? string.Empty : relative[..slash];
    }

    private static string LastSegment(string relative)
    {
        int slash = relative.LastIndexOf('\\');
        return slash < 0 ? relative : relative[(slash + 1)..];
    }

    private static bool IsSameOrUnder(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || IsUnder(path, folder);

    private static bool IsUnder(string path, string folder) =>
        path.Length > folder.Length
        && path[folder.Length] == '\\'
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Ignora `_argos` y los ficheros temporales (`~*`, `*.tmp`, `.*`).</summary>
    private static bool IsIgnored(string relative)
    {
        if (relative.Length == 0)
            return false;

        string[] parts = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;
        if (string.Equals(parts[0], IgnoredRootFolder, StringComparison.OrdinalIgnoreCase))
            return true;

        // Una carpeta oculta (`.*`) no entra en la colección y tampoco se vigila.
        foreach (string part in parts)
        {
            if (part.Length > 0 && part[0] == '.')
                return true;
        }

        string name = parts[^1];
        return name.StartsWith('~') || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Detiene los avisos; después de esto no se lanza ningún evento.</summary>
    public void Dispose()
    {
        Timer? quiet;
        Timer? retry;
        FileSystemWatcher? watcher;
        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            quiet = _quietTimer;
            retry = _retryTimer;
            watcher = _watcher;
            _quietTimer = null;
            _retryTimer = null;
            _watcher = null;
            _changed.Clear();
            _deleted.Clear();
            _renames.Clear();
        }

        quiet?.Dispose();
        retry?.Dispose();
        watcher?.Dispose();
    }
}
