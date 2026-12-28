using System.IO;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Caché de blobs regenerable: miniaturas (`thumbs.db`) y recortes de cara (`faces.db`).</summary>
public sealed class BlobCache : IDisposable
{
    private enum CacheKind { Thumbs, Crops }

    /// <summary>Parámetros por consulta por debajo del límite de SQLite (999 por defecto).</summary>
    private const int MaxParameters = 900;

    private readonly SqliteConnection _connection;
    private readonly CacheKind _kind;
    private int _disposed;

    private BlobCache(SqliteConnection connection, CacheKind kind)
    {
        _connection = connection;
        _kind = kind;
    }

    /// <summary>Abre (o crea, salvo en solo lectura) `thumbs.db` en el directorio indicado.</summary>
    public static BlobCache OpenThumbs(string argosDir, JournalMode mode, bool readOnly = false) =>
        Open(argosDir, mode, readOnly, "thumbs.db", Schema.CreateThumbsSql, CacheKind.Thumbs);

    /// <summary>Abre (o crea, salvo en solo lectura) `faces.db` en el directorio indicado.</summary>
    public static BlobCache OpenFaceCrops(string argosDir, JournalMode mode, bool readOnly = false) =>
        Open(argosDir, mode, readOnly, "faces.db", Schema.CreateFaceCropsSql, CacheKind.Crops);

    /// <summary>
    /// Devuelve el blob, o null si falta. En miniaturas, si <paramref name="expectedStamp"/>
    /// no coincide con el sello guardado, también devuelve null; en recortes de cara
    /// (<c>faces.db</c>) no hay sello y el parámetro se ignora.
    /// </summary>
    public byte[]? Get(long key, long? expectedStamp = null)
    {
        using var cmd = _connection.CreateCommand();
        if (_kind == CacheKind.Crops)
        {
            cmd.CommandText = "SELECT jpeg FROM crops WHERE face_id = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as byte[];
        }

        cmd.CommandText = "SELECT mtime_utc, jpeg FROM thumbs WHERE photo_id = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        if (expectedStamp is long expected && reader.GetInt64(0) != expected)
            return null;
        return (byte[])reader[1];
    }

    /// <summary>
    /// Devuelve las miniaturas presentes de las fotos indicadas en una sola consulta (por lotes,
    /// en trozos para no rebasar el límite de parámetros de SQLite). Solo para `thumbs.db`.
    /// </summary>
    /// <exception cref="InvalidOperationException">Si la caché no es de miniaturas.</exception>
    public IReadOnlyDictionary<long, (long MtimeUtc, byte[] Jpeg)> GetThumbs(IReadOnlyCollection<long> photoIds)
    {
        if (_kind != CacheKind.Thumbs)
            throw new InvalidOperationException("GetThumbs solo vale para thumbs.db.");

        var result = new Dictionary<long, (long, byte[])>();
        if (photoIds is null || photoIds.Count == 0)
            return result;

        foreach (long[] chunk in Chunks(photoIds.Distinct().ToArray(), MaxParameters))
        {
            string placeholders = string.Join(',', chunk.Select((_, i) => "$p" + i));
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = $"SELECT photo_id, mtime_utc, jpeg FROM thumbs WHERE photo_id IN ({placeholders});";
            for (int i = 0; i < chunk.Length; i++)
                cmd.Parameters.AddWithValue("$p" + i, chunk[i]);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                result[reader.GetInt64(0)] = (reader.GetInt64(1), (byte[])reader[2]);
        }

        return result;
    }

    /// <summary>
    /// Guarda o reemplaza varias miniaturas en una sola transacción; pensado para la generación
    /// en segundo plano, donde una transacción por blob sería muy costosa. Solo para `thumbs.db`.
    /// </summary>
    /// <exception cref="InvalidOperationException">Si la caché no es de miniaturas.</exception>
    public void PutThumbs(IReadOnlyList<(long PhotoId, long MtimeUtc, byte[] Jpeg)> items)
    {
        if (_kind != CacheKind.Thumbs)
            throw new InvalidOperationException("PutThumbs solo vale para thumbs.db.");
        if (items is null || items.Count == 0)
            return;

        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText =
            "INSERT INTO thumbs(photo_id, mtime_utc, jpeg) VALUES($key, $stamp, $data) " +
            "ON CONFLICT(photo_id) DO UPDATE SET mtime_utc = excluded.mtime_utc, jpeg = excluded.jpeg;";
        SqliteParameter key = cmd.Parameters.Add("$key", SqliteType.Integer);
        SqliteParameter stamp = cmd.Parameters.Add("$stamp", SqliteType.Integer);
        SqliteParameter data = cmd.Parameters.Add("$data", SqliteType.Blob);
        foreach ((long photoId, long mtimeUtc, byte[] jpeg) in items)
        {
            key.Value = photoId;
            stamp.Value = mtimeUtc;
            data.Value = jpeg;
            cmd.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Guarda o reemplaza el blob con su sello.</summary>
    public void Put(long key, byte[] data, long stamp = 0)
    {
        if (data is null)
            throw new ArgumentNullException(nameof(data));

        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        if (_kind == CacheKind.Crops)
        {
            cmd.CommandText =
                "INSERT INTO crops(face_id, jpeg) VALUES($key, $data) " +
                "ON CONFLICT(face_id) DO UPDATE SET jpeg = excluded.jpeg;";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$data", data);
        }
        else
        {
            cmd.CommandText =
                "INSERT INTO thumbs(photo_id, mtime_utc, jpeg) VALUES($key, $stamp, $data) " +
                "ON CONFLICT(photo_id) DO UPDATE SET mtime_utc = excluded.mtime_utc, jpeg = excluded.jpeg;";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$stamp", stamp);
            cmd.Parameters.AddWithValue("$data", data);
        }
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Borra el blob de la clave indicada.</summary>
    public void Delete(long key)
    {
        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = _kind == CacheKind.Crops
            ? "DELETE FROM crops WHERE face_id = $key;"
            : "DELETE FROM thumbs WHERE photo_id = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Atómico: un cierre con trabajo de fondo a medias no debe liberar la conexión dos veces.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _connection.Dispose();
    }

    private static BlobCache Open(string argosDir, JournalMode mode, bool readOnly, string fileName, string schemaSql, CacheKind kind)
    {
        if (argosDir is null)
            throw new ArgumentNullException(nameof(argosDir));

        string filePath = Path.Combine(argosDir, fileName);
        bool inMemory = readOnly && !File.Exists(filePath);
        if (!readOnly)
            Directory.CreateDirectory(argosDir);
        SqliteConnection connection = inMemory
            ? StorageUtil.OpenDatabase(":memory:", JournalMode.Delete)
            : StorageUtil.OpenDatabase(filePath, mode, readOnly, tuneForBlobs: true);
        try
        {
            if (!readOnly || inMemory)
                connection.Execute(schemaSql);
            return new BlobCache(connection, kind);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static IEnumerable<long[]> Chunks(long[] values, int size)
    {
        for (int i = 0; i < values.Length; i += size)
            yield return values[i..Math.Min(i + size, values.Length)];
    }
}
