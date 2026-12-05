using System.Diagnostics;
using System.Globalization;
using System.IO;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Collections;

/// <summary>Opciones de apertura de una colección.</summary>
public sealed record CollectionOpenOptions(
    bool ForceReadOnly = false,
    TimeSpan? LockStaleAfter = null,
    BackupPolicy? Backups = null,
    string? ReadOnlyReason = null);

/// <summary>Resultado de la comprobación de integridad al abrir.</summary>
public sealed record IntegrityResult(bool Ok, string Detail, string? LatestBackup);

/// <summary>
/// Sesión abierta sobre una colección: abre las bases, toma el bloqueo de escritor,
/// comprueba la integridad y hace copias de `argos.db`.
/// </summary>
public sealed class CollectionSession : IDisposable
{
    /// <summary>Tiempo sin latido tras el cual un bloqueo de otro equipo se considera caducado.</summary>
    public static TimeSpan DefaultStaleAfter { get; } = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan DefaultBackupInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(1);

    private readonly CollectionLock? _lock;
    private readonly BackupPolicy _backupPolicy;
    private Timer? _heartbeat;
    private long _changesAtOpen;
    private int _disposed;

    private CollectionSession(
        string rootPath,
        string argosDir,
        bool readOnly,
        string? readOnlyReason,
        IntegrityResult integrity,
        CatalogDb db,
        VectorStore vectors,
        BlobCache thumbs,
        BlobCache faceCrops,
        CollectionLock? collectionLock,
        BackupPolicy backupPolicy)
    {
        RootPath = rootPath;
        ArgosDir = argosDir;
        ReadOnly = readOnly;
        ReadOnlyReason = readOnlyReason;
        Integrity = integrity;
        Db = db;
        Vectors = vectors;
        Thumbs = thumbs;
        FaceCrops = faceCrops;
        _lock = collectionLock;
        _backupPolicy = backupPolicy;
    }

    /// <summary>Ruta completa normalizada de la colección, sin barra final.</summary>
    public string RootPath { get; }

    /// <summary>Directorio de sistema `_argos` de la colección.</summary>
    public string ArgosDir { get; }

    /// <summary>Indica si la colección se abrió en solo lectura.</summary>
    public bool ReadOnly { get; }

    /// <summary>Motivo por el que la colección es de solo lectura, o null.</summary>
    public string? ReadOnlyReason { get; }

    /// <summary>Resultado de la comprobación de integridad al abrir.</summary>
    public IntegrityResult Integrity { get; }

    /// <summary>Base de datos principal `argos.db`.</summary>
    public CatalogDb Db { get; }

    /// <summary>Huellas de caras e imágenes (`vectors.db`).</summary>
    public VectorStore Vectors { get; }

    /// <summary>Miniaturas (`thumbs.db`).</summary>
    public BlobCache Thumbs { get; }

    /// <summary>Recortes de cara (`faces.db`).</summary>
    public BlobCache FaceCrops { get; }

    /// <summary>Directorio `_argos\audio`; se crea la primera vez que se pide (nunca en solo lectura).</summary>
    public string AudioDir
    {
        get
        {
            string dir = Path.Combine(ArgosDir, "audio");
            if (!ReadOnly)
                Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Directorio `_argos\xmp` para los XMP exportados.</summary>
    public string XmpDir => Path.Combine(ArgosDir, "xmp");

    /// <summary>Abre una colección: crea `_argos`, toma el bloqueo, comprueba integridad y abre las bases.</summary>
    public static CollectionSession Open(string rootPath, CollectionOpenOptions? options = null)
    {
        if (rootPath is null)
            throw new ArgumentNullException(nameof(rootPath));

        options ??= new CollectionOpenOptions();

        string root = ResolveRoot(rootPath);
        string argosDir = Path.Combine(root, "_argos");

        JournalMode mode = DriveKind.IsNetwork(root) ? JournalMode.Delete : JournalMode.Wal;
        TimeSpan staleAfter = options.LockStaleAfter ?? DefaultStaleAfter;

        CollectionLock? collectionLock = null;
        bool readOnly = options.ForceReadOnly;
        string? readOnlyReason = readOnly ? options.ReadOnlyReason : null;

        if (!readOnly)
        {
            // Solo se toca `_argos` para escribir: una colección forzada a solo lectura no debe
            // crear la carpeta ni el bloqueo si aún no tiene datos.
            EnsureSystemDirectory(argosDir);
            collectionLock = CollectionLock.TryAcquire(argosDir, staleAfter, out LockInfo? holder);
            if (collectionLock is null)
            {
                readOnly = true;
                readOnlyReason = ReasonFromHolder(holder!);
            }
        }

        CatalogDb? db = null;
        VectorStore? vectors = null;
        BlobCache? thumbs = null;
        BlobCache? faceCrops = null;
        try
        {
            (CatalogDb openedCatalog, IntegrityResult integrity) = OpenCatalogDatabases(root, argosDir, mode, readOnly);
            db = openedCatalog;

            if (!integrity.Ok)
            {
                readOnly = true;
                readOnlyReason ??= "Base de datos dañada";
            }

            // Las cachés regenerables pueden faltar (colecciones copiadas sin ellas): en solo lectura
            // se abren en memoria si el fichero no existe, para no escribir en la colección.
            vectors = VectorStore.Open(argosDir, mode, readOnly);
            thumbs = BlobCache.OpenThumbs(argosDir, mode, readOnly);
            faceCrops = BlobCache.OpenFaceCrops(argosDir, mode, readOnly);

            if (readOnly && collectionLock is not null)
            {
                collectionLock.Dispose();
                collectionLock = null;
            }

            var session = new CollectionSession(root, argosDir, readOnly, readOnlyReason, integrity,
                db, vectors, thumbs, faceCrops, collectionLock, options.Backups ?? new BackupPolicy());

            session.BackupIfNeeded(atOpen: true);
            session._changesAtOpen = session.TotalChanges();
            session.StartHeartbeat();

            // Tarea 118: las impresiones que quedaron pendientes de este equipo se pasan al
            // registro en cuanto la colección se puede escribir.
            if (!session.ReadOnly)
            {
                try
                {
                    PrintLogRepository.DrainPending(session);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Un registro pendiente ilegible no debe impedir abrir la colección.
                    Trace.TraceWarning(
                        $"No puedo volcar las impresiones pendientes de «{root}»: {ex.Message}");
                }
            }

            db = null;
            vectors = null;
            thumbs = null;
            faceCrops = null;
            collectionLock = null;
            return session;
        }
        finally
        {
            faceCrops?.Dispose();
            thumbs?.Dispose();
            vectors?.Dispose();
            if (db is not null)
            {
                SqliteConnection.ClearPool(db.Catalog.Connection);
                db.Dispose();
            }
            collectionLock?.Dispose();
        }
    }

    /// <summary>Cierra las bases, suelta el bloqueo y hace copia si hubo cambios.</summary>
    public void Dispose()
    {
        // Atómico: cerrar la colección no debe liberar dos veces las mismas bases.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _heartbeat?.Dispose();

        try
        {
            BackupIfNeeded(atOpen: false);
        }
        finally
        {
            FaceCrops.Dispose();
            Thumbs.Dispose();
            Vectors.Dispose();

            // Sin vaciar el pool, la conexión queda abierta y bloquea `argos.db` y su `-wal`.
            SqliteConnection.ClearPool(Db.Catalog.Connection);
            Db.Dispose();
            _lock?.Dispose();
        }
    }

    private static string ResolveRoot(string rootPath)
    {
        if (!Directory.Exists(rootPath))
            throw new CollectionNotFoundException(rootPath);

        string full = Path.GetFullPath(rootPath);
        string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? full : trimmed;
    }

    private static void EnsureSystemDirectory(string argosDir)
    {
        try
        {
            Directory.CreateDirectory(argosDir);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new CollectionAccessException(argosDir, ex);
        }
    }

    private static string ReasonFromHolder(LockInfo holder) =>
        $"Abierta en {holder.Machine} desde {holder.StartedUtc.ToLocalTime():dd/MM/yyyy HH:mm}";

    private void StartHeartbeat()
    {
        if (_lock is not null)
            _heartbeat = new Timer(_ => SafeHeartbeat(_lock), null, HeartbeatInterval, HeartbeatInterval);
    }

    private static (CatalogDb Db, IntegrityResult Integrity) OpenCatalogDatabases(string root, string argosDir,
        JournalMode mode, bool readOnly)
    {
        bool hasData = CollectionProbe.HasArgosData(root);

        if (readOnly)
        {
            if (!hasData)
                throw new InvalidOperationException(
                    $"La colección '{root}' no se puede abrir en solo lectura: todavía no existe '_argos\\argos.db'. " +
                    "Ábrela una primera vez en modo escritura para crearla.");

            CatalogDb readOnlyDb = OpenReadOnly(argosDir, mode, root);
            return (readOnlyDb, QuickCheck(readOnlyDb, root));
        }

        if (!hasData)
        {
            CatalogDb created = CatalogDb.Open(argosDir, mode, readOnly: false);
            return (created, QuickCheck(created, root));
        }

        try
        {
            CatalogDb writable = CatalogDb.Open(argosDir, mode, readOnly: false);
            IntegrityResult integrity = QuickCheck(writable, root);
            if (integrity.Ok)
                return (writable, integrity);

            SqliteConnection.ClearPool(writable.Catalog.Connection);
            writable.Dispose();
            return (OpenReadOnly(argosDir, mode, root), integrity);
        }
        catch (SqliteException ex) when (IsCorruption(ex))
        {
            QuarantineCorruptDatabase(argosDir);
            using (CatalogDb.Open(argosDir, mode, readOnly: false))
            {
                // Crea una base nueva y vacía donde estaba la ilegible.
            }
            SqliteConnection.ClearAllPools();

            CatalogDb recovered = OpenReadOnly(argosDir, mode, root);
            var integrity = new IntegrityResult(false, "La base de datos no es legible: " + ex.Message,
                CollectionProbe.ListBackups(root).FirstOrDefault());
            return (recovered, integrity);
        }
    }

    private static CatalogDb OpenReadOnly(string argosDir, JournalMode mode, string root)
    {
        try
        {
            return CatalogDb.Open(argosDir, mode, readOnly: true);
        }
        catch (SqliteException ex)
        {
            throw new InvalidOperationException($"No puedo abrir la base de datos de '{root}' en solo lectura.", ex);
        }
    }

    private static void QuarantineCorruptDatabase(string argosDir)
    {
        SqliteConnection.ClearAllPools();
        string backupsDir = Path.Combine(argosDir, "backups");
        Directory.CreateDirectory(backupsDir);

        string dbPath = Path.Combine(argosDir, "argos.db");
        if (File.Exists(dbPath))
        {
            string target = Path.Combine(backupsDir,
                "argos-danada-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".db");
            File.Move(dbPath, target, overwrite: true);
        }

        DeleteIfExists(dbPath + "-wal");
        DeleteIfExists(dbPath + "-shm");
    }

    private static bool IsCorruption(SqliteException ex) =>
        ex.SqliteErrorCode is 11 or 26
        || ex.Message.Contains("not a database", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("malformed", StringComparison.OrdinalIgnoreCase);

    private static IntegrityResult QuickCheck(CatalogDb db, string root)
    {
        string? latest = CollectionProbe.ListBackups(root).FirstOrDefault();
        try
        {
            string result = db.QuickCheck();
            return new IntegrityResult(result == "ok", result, latest);
        }
        catch (SqliteException ex)
        {
            return new IntegrityResult(false, ex.Message, latest);
        }
    }

    private static void SafeHeartbeat(CollectionLock collectionLock)
    {
        try
        {
            collectionLock.Heartbeat();
        }
        catch (ObjectDisposedException)
        {
            // La sesión se cerró mientras el temporizador disparaba; el latido ya no importa.
        }
    }

    private void BackupIfNeeded(bool atOpen)
    {
        if (ReadOnly || !Integrity.Ok)
            return;

        IReadOnlyList<(string Path, DateTime Date)> backups = CollectionProbe.ListBackupEntries(RootPath);
        DateTime? newest = backups.Count > 0 ? File.GetLastWriteTimeUtc(backups[0].Path) : null;
        if (atOpen && (newest is null || DateTime.UtcNow - newest.Value < EffectiveInterval()))
            return;

        bool changed = newest is null
            || TotalChanges() > _changesAtOpen
            || File.GetLastWriteTimeUtc(Path.Combine(ArgosDir, "argos.db")) > newest.Value;
        if (!changed)
            return;

        string dir = Path.Combine(ArgosDir, "backups");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "argos-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".db");
        Db.BackupTo(file);
        PruneBackups();
    }

    private TimeSpan EffectiveInterval() => _backupPolicy.MinInterval ?? DefaultBackupInterval;

    private long TotalChanges()
    {
        using var cmd = Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT total_changes();";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Conserva la última copia de cada uno de los últimos días y semanas ISO; borra el resto.</summary>
    private void PruneBackups()
    {
        IReadOnlyList<(string Path, DateTime Date)> entries = CollectionProbe.ListBackupEntries(RootPath);
        if (entries.Count == 0)
            return;

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<IGrouping<DateTime, (string Path, DateTime Date)>> days = entries
            .GroupBy(entry => entry.Date.Date)
            .OrderByDescending(group => group.Key)
            .Take(_backupPolicy.KeepDaily);
        foreach (var group in days)
            keep.Add(group.OrderByDescending(entry => entry.Date).First().Path);

        IEnumerable<IGrouping<DateTime, (string Path, DateTime Date)>> weeks = entries
            .GroupBy(entry => IsoWeekStart(entry.Date))
            .OrderByDescending(group => group.Key)
            .Take(_backupPolicy.KeepWeekly);
        foreach (var group in weeks)
            keep.Add(group.OrderByDescending(entry => entry.Date).First().Path);

        foreach ((string path, _) in entries)
        {
            if (!keep.Contains(path))
                File.Delete(path);
        }
    }

    private static DateTime IsoWeekStart(DateTime date)
    {
        int week = ISOWeek.GetWeekOfYear(date);
        int year = ISOWeek.GetYear(date);
        return ISOWeek.ToDateTime(year, week, DayOfWeek.Monday);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
