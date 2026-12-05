using Argos.Core.Collections;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Utilidades compartidas para abrir y preparar conexiones SQLite.</summary>
internal static class StorageUtil
{
    /// <summary>Milisegundos de espera ante una base ocupada por otro proceso.</summary>
    public const int BusyTimeoutMs = 5000;

    /// <summary>Caché de páginas para las bases de blobs (miniaturas), en KiB (16 MiB).</summary>
    private const int BlobCacheSizeKb = 16384;

    /// <summary>
    /// Tamaño de memoria mapeada (mmap) para las bases de blobs locales, en bytes (256 MiB).
    /// En una unidad de red no se usa: el mapeo de fichero remoto no aporta y puede fallar.
    /// </summary>
    private const long BlobMmapSizeBytes = 268435456;

    /// <summary>
    /// Abre una conexión a la base indicada y fija los pragmas comunes. <paramref name="tuneForBlobs"/>
    /// amplía la caché de páginas y activa mmap (solo en disco local): las miniaturas de una
    /// colección son muchos blobs leídos en ráfaga (docs/modulos/almacen.md).
    /// </summary>
    public static SqliteConnection OpenDatabase(string filePath, JournalMode mode, bool readOnly = false,
        bool tuneForBlobs = false)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA busy_timeout={BusyTimeoutMs}; PRAGMA foreign_keys=ON;";
            if (tuneForBlobs)
                cmd.CommandText += $" PRAGMA cache_size=-{BlobCacheSizeKb};";
            cmd.ExecuteNonQuery();

            if (tuneForBlobs && !DriveKind.IsNetwork(filePath))
            {
                cmd.CommandText = $"PRAGMA mmap_size={BlobMmapSizeBytes};";
                cmd.ExecuteScalar();
            }

            // El modo de diario no se puede cambiar en solo lectura.
            if (!readOnly)
            {
                cmd.CommandText = mode == JournalMode.Wal ? "PRAGMA journal_mode=WAL;" : "PRAGMA journal_mode=DELETE;";
                cmd.ExecuteScalar();
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Ejecuta un bloque SQL sin resultados.</summary>
    public static void Execute(this SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Identificador autogenerado por la última inserción.</summary>
    public static long LastInsertId(this SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT last_insert_rowid();";
        return (long)cmd.ExecuteScalar()!;
    }
}
