using System.IO;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Base regenerable `vectors.db` con las huellas de caras e imágenes.</summary>
public sealed class VectorStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private int _disposed;

    private VectorStore(SqliteConnection connection) => _connection = connection;

    /// <summary>Abre (o crea, salvo en solo lectura) `vectors.db` en el directorio indicado.</summary>
    public static VectorStore Open(string argosDir, JournalMode mode, bool readOnly = false)
    {
        if (argosDir is null)
            throw new ArgumentNullException(nameof(argosDir));

        string filePath = Path.Combine(argosDir, "vectors.db");
        if (readOnly && !File.Exists(filePath))
            return OpenInMemory();

        if (!readOnly)
            Directory.CreateDirectory(argosDir);
        SqliteConnection connection = StorageUtil.OpenDatabase(filePath, mode, readOnly);
        try
        {
            if (!readOnly)
                connection.Execute(Schema.CreateVectorsSql);
            return new VectorStore(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // En solo lectura no se crea el fichero si falta: se trabaja con una base vacía en memoria.
    private static VectorStore OpenInMemory()
    {
        SqliteConnection connection = StorageUtil.OpenDatabase(":memory:", JournalMode.Delete);
        try
        {
            connection.Execute(Schema.CreateVectorsSql);
            return new VectorStore(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Guarda o reemplaza el vector de una cara para un modelo.</summary>
    public void PutFaceVector(long faceId, string modelId, float[] v)
    {
        Upsert("face_vectors", "face_id", faceId, modelId, v);
    }

    /// <summary>Guarda o reemplaza el vector de una imagen para un modelo.</summary>
    public void PutImageVector(long photoId, string modelId, float[] v)
    {
        Upsert("image_vectors", "photo_id", photoId, modelId, v);
    }

    /// <summary>Vectores de cara de un modelo, opcionalmente limitados a unos ids.</summary>
    public IReadOnlyDictionary<long, float[]> GetFaceVectors(string modelId, IReadOnlyCollection<long>? faceIds = null)
    {
        return ReadVectors("face_vectors", "face_id", modelId, faceIds);
    }

    /// <summary>Vectores de imagen de un modelo.</summary>
    public IReadOnlyDictionary<long, float[]> GetImageVectors(string modelId)
    {
        return ReadVectors("image_vectors", "photo_id", modelId, null);
    }

    /// <summary>Borra los vectores de las caras indicadas, de todos los modelos.</summary>
    public void DeleteFaceVectors(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds.Count == 0)
            return;

        using var transaction = _connection.BeginTransaction();
        foreach (long faceId in faceIds.Distinct())
        {
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "DELETE FROM face_vectors WHERE face_id = $id;";
            cmd.Parameters.AddWithValue("$id", faceId);
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>Borra los vectores de una imagen, de todos los modelos.</summary>
    public void DeleteImageVector(long photoId)
    {
        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "DELETE FROM image_vectors WHERE photo_id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Atómico: un cierre con análisis a medias no debe liberar la conexión dos veces.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _connection.Dispose();
    }

    private void Upsert(string table, string keyColumn, long key, string modelId, float[] v)
    {
        if (v is null)
            throw new ArgumentNullException(nameof(v));

        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText =
            $"INSERT INTO {table}({keyColumn}, model_id, vec) VALUES($key, $model, $vec) " +
            $"ON CONFLICT({keyColumn}, model_id) DO UPDATE SET vec = excluded.vec;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$model", modelId);
        cmd.Parameters.AddWithValue("$vec", ToBytes(v));
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    private IReadOnlyDictionary<long, float[]> ReadVectors(string table, string keyColumn, string modelId,
        IReadOnlyCollection<long>? keys)
    {
        var vectors = new Dictionary<long, float[]>();
        using var cmd = _connection.CreateCommand();

        if (keys is not null)
        {
            if (keys.Count == 0)
                return vectors;

            var names = new List<string>(keys.Count);
            int index = 0;
            foreach (long key in keys)
            {
                string name = "$k" + index;
                names.Add(name);
                cmd.Parameters.AddWithValue(name, key);
                index++;
            }
            cmd.CommandText =
                $"SELECT {keyColumn}, vec FROM {table} WHERE model_id = $model AND {keyColumn} IN ({string.Join(", ", names)});";
        }
        else
        {
            cmd.CommandText = $"SELECT {keyColumn}, vec FROM {table} WHERE model_id = $model;";
        }
        cmd.Parameters.AddWithValue("$model", modelId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            vectors[reader.GetInt64(0)] = FromBytes((byte[])reader[1]);
        return vectors;
    }

    private static byte[] ToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] FromBytes(byte[] bytes)
    {
        var v = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, v, 0, bytes.Length);
        return v;
    }
}
