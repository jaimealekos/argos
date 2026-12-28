using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Modo de diario de la base de datos SQLite.</summary>
public enum JournalMode { Wal, Delete }

/// <summary>Base de datos `argos.db` de una colección: conexión, esquema y servicios asociados.</summary>
public sealed class CatalogDb : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AsyncLocal<int> _metadataTrackingSuspended;
    private bool _disposed;

    /// <summary>Directorio de sistema `_argos` que contiene las bases.</summary>
    public string ArgosDir { get; }

    /// <summary>Indica si la colección se abrió en solo lectura.</summary>
    public bool ReadOnly { get; }

    /// <summary>GUID de la colección, creado al crear la base.</summary>
    public string CollectionId { get; }

    /// <summary>Lecturas y escrituras sobre la colección.</summary>
    public Catalog Catalog { get; }

    /// <summary>Pila de deshacer de las ediciones del usuario.</summary>
    public UndoStack Undo { get; }

    private CatalogDb(string argosDir, SqliteConnection connection, bool readOnly, string collectionId,
        AsyncLocal<int> metadataTrackingSuspended, bool hasMetadataV2, bool hasPortraitCrop, bool hasAudioNotes)
    {
        ArgosDir = argosDir;
        _connection = connection;
        _metadataTrackingSuspended = metadataTrackingSuspended;
        ReadOnly = readOnly;
        CollectionId = collectionId;
        Undo = new UndoStack();
        Catalog = new Catalog(connection, Undo, readOnly, hasMetadataV2, hasPortraitCrop, hasAudioNotes);
    }

    /// <summary>
    /// Suspende los disparadores que marcan fotos para escribir sus metadatos (escaneo e
    /// importación). Devuelve un ámbito que los reactiva al cerrarse.
    /// </summary>
    public IDisposable SuspendMetadataTracking()
    {
        _metadataTrackingSuspended.Value++;
        return new TrackingScope(_metadataTrackingSuspended);
    }

    /// <summary>Abre (o crea, salvo en solo lectura) la base de una colección.</summary>
    public static CatalogDb Open(string argosDir, JournalMode mode, bool readOnly)
    {
        if (argosDir is null)
            throw new ArgumentNullException(nameof(argosDir));

        string dbPath = Path.Combine(argosDir, "argos.db");
        if (!readOnly)
            Directory.CreateDirectory(argosDir);

        SqliteConnection connection = StorageUtil.OpenDatabase(dbPath, mode, readOnly);
        var metadataTracking = new AsyncLocal<int>();
        try
        {
            // Las funciones de filtro se registran una sola vez, sin sentencias activas.
            SqliteFunctions.Register(connection);
            RegisterMetadataTracking(connection, metadataTracking);

            int schemaVersion;
            if (readOnly)
            {
                schemaVersion = ReadSchemaVersion(connection);
                if (schemaVersion > Schema.CurrentVersion)
                    throw new SchemaTooNewException(schemaVersion);
            }
            else
            {
                ApplyMigrations(connection);
                SeedDefaults(connection);
                schemaVersion = ReadSchemaVersion(connection);
            }

            string? collectionId = ReadMeta(connection, "collection_id")
                ?? throw new InvalidOperationException("La base de datos no tiene collection_id; ¿está corrupta?");
            return new CatalogDb(argosDir, connection, readOnly, collectionId, metadataTracking,
                schemaVersion >= 2, schemaVersion >= 3, schemaVersion >= 5);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Resultado de `PRAGMA quick_check`; «ok» si todo está bien.</summary>
    public string QuickCheck()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check;";
        return cmd.ExecuteScalar() as string ?? string.Empty;
    }

    /// <summary>Copia la base completa a otro fichero mediante `VACUUM INTO` (solo lee la base).</summary>
    public void BackupTo(string filePath)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        if (File.Exists(filePath))
            File.Delete(filePath);

        string escaped = filePath.Replace("'", "''");
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"VACUUM INTO '{escaped}';";
        cmd.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _connection.Dispose();
    }

    private static void ApplyMigrations(SqliteConnection connection)
    {
        connection.Execute("CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);");

        int current = ReadSchemaVersion(connection);
        if (current > Schema.CurrentVersion)
            throw new SchemaTooNewException(current);
        if (current == Schema.CurrentVersion)
            return;

        using var transaction = connection.BeginTransaction();
        foreach ((int version, string sql) in Schema.Migrations)
        {
            if (version <= current)
                continue;
            connection.Execute(sql, transaction);
            current = version;
        }

        using var setVersion = connection.CreateCommand();
        setVersion.Transaction = transaction;
        setVersion.CommandText = "INSERT INTO meta(key, value) VALUES('schema_version', $v) " +
            "ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        setVersion.Parameters.AddWithValue("$v", current.ToString(CultureInfo.InvariantCulture));
        setVersion.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void SeedDefaults(SqliteConnection connection)
    {
        connection.Execute(
            "INSERT OR IGNORE INTO meta(key, value) VALUES('collection_id', '" + Guid.NewGuid().ToString() + "');");
        connection.Execute(
            "INSERT OR IGNORE INTO meta(key, value) VALUES('created_utc', '" +
            DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "');");
        connection.Execute("INSERT OR IGNORE INTO settings(key, value) VALUES('ignored_folder_names', '');");
    }

    private static int ReadSchemaVersion(SqliteConnection connection)
    {
        // Si `meta` aún no existe (base nueva), la versión es 0.
        using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'meta';";
            if (Convert.ToInt64(exists.ExecuteScalar()) == 0)
                return 0;
        }

        string? value = ReadMeta(connection, "schema_version");
        return value is not null && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version)
            ? version
            : 0;
    }

    private static string? ReadMeta(SqliteConnection connection, string key)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void RegisterMetadataTracking(SqliteConnection connection, AsyncLocal<int> suspended)
    {
        connection.CreateFunction("argos_track", () => suspended.Value == 0 ? 1L : 0L);
    }

    private sealed class TrackingScope : IDisposable
    {
        private AsyncLocal<int>? _suspended;

        public TrackingScope(AsyncLocal<int> suspended) => _suspended = suspended;

        public void Dispose()
        {
            AsyncLocal<int>? suspended = _suspended;
            _suspended = null;
            if (suspended is not null && suspended.Value > 0)
                suspended.Value--;
        }
    }
}
