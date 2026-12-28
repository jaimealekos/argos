using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Tests.Faces;

/// <summary>Utilidades compartidas por las pruebas del módulo caras.</summary>
internal static class Faces
{
    /// <summary>Dimensión de los vectores sintéticos (ArcFace).</summary>
    public const int Dim = 512;

    /// <summary>Identificador del modelo sintético.</summary>
    public const string Model = "test-model";

    /// <summary>Ruido que deja una similitud intra-grupo de ≈ 0,7.</summary>
    public const double Noise = 0.029;

    /// <summary>Inserta una foto en la carpeta de su ruta.</summary>
    public static long AddPhoto(CatalogDb db, string relPath)
    {
        long folderId = db.Catalog.EnsureFolder(RelPath.Parent(relPath));
        return db.Catalog.InsertPhoto(Samples.Photo(folderId, relPath));
    }

    /// <summary>Inserta una cara y la devuelve.</summary>
    public static long AddFace(CatalogDb db, long photoId, FaceState state, long? personId = null)
        => db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0.1, 0.1, 0.2, 0.2), personId, state,
            FaceSource.Detector, 0.9));

    /// <summary>Inserta foto, cara y vector en un paso.</summary>
    public static long AddFaceWithVector(CollectionSession session, int index, float[] vector, long? personId, FaceState state)
    {
        long photoId = AddPhoto(session.Db, $"fotos/foto-{index:D4}.jpg");
        long faceId = AddFace(session.Db, photoId, state, personId);
        session.Vectors.PutFaceVector(faceId, Model, vector);
        return faceId;
    }

    /// <summary>Inserta foto, cara y vector con la ruta relativa indicada.</summary>
    public static long AddFaceInFolder(CollectionSession session, string relPath, float[] vector, long? personId, FaceState state)
    {
        long photoId = AddPhoto(session.Db, relPath);
        long faceId = AddFace(session.Db, photoId, state, personId);
        session.Vectors.PutFaceVector(faceId, Model, vector);
        return faceId;
    }

    /// <summary>Inserta muchas caras sueltas (sin persona, sugerencia ni grupo) en una transacción.</summary>
    public static long[] SeedLooseFaces(CollectionSession session, int count)
    {
        long[] ids = Enumerable.Range(1, count).Select(index => (long)index).ToArray();
        long folderId = session.Db.Catalog.EnsureFolder("fotos");
        SeedFaces(session, folderId, Array.Empty<long>(), ids, 0, new Dictionary<long, float[]>());
        return ids;
    }

    /// <summary>Inserta muchas fotos, caras y vectores de golpe (sin una transacción por fila).</summary>
    public static void SeedFaces(CollectionSession session, long folderId, long[] confirmedIds, long[] unconfirmedIds,
        long personId, IReadOnlyDictionary<long, float[]> vectors)
    {
        using (var transaction = session.Db.Catalog.Connection.BeginTransaction())
        {
            using var photo = session.Db.Catalog.Connection.CreateCommand();
            photo.Transaction = transaction;
            photo.CommandText = "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, " +
                "width, height, orientation, user_rotation, rating, pick, color, missing, added_utc) " +
                "VALUES($id, $folder, $name, $path, 100, 0, $hash, 10, 20, 1, 0, 0, 0, 0, 0, 0);";
            var photoId = photo.Parameters.Add("$id", SqliteType.Integer);
            var folder = photo.Parameters.Add("$folder", SqliteType.Integer);
            var name = photo.Parameters.Add("$name", SqliteType.Text);
            var path = photo.Parameters.Add("$path", SqliteType.Text);
            var hash = photo.Parameters.Add("$hash", SqliteType.Text);

            using var face = session.Db.Catalog.Connection.CreateCommand();
            face.Transaction = transaction;
            face.CommandText = "INSERT INTO faces(id, photo_id, x, y, w, h, person_id, state, source, created_utc) " +
                "VALUES($id, $photo, 0.1, 0.1, 0.2, 0.2, $person, $state, 1, 0);";
            var faceId = face.Parameters.Add("$id", SqliteType.Integer);
            var facePhoto = face.Parameters.Add("$photo", SqliteType.Integer);
            var facePerson = face.Parameters.Add("$person", SqliteType.Integer);
            var faceState = face.Parameters.Add("$state", SqliteType.Integer);

            void Insert(long id, FaceState state, long? person)
            {
                string fileName = $"f{id:D6}.jpg";
                photoId.Value = id;
                folder.Value = folderId;
                name.Value = fileName;
                path.Value = $"fotos/{fileName}";
                hash.Value = "hash-" + id;
                photo.ExecuteNonQuery();

                faceId.Value = id;
                facePhoto.Value = id;
                facePerson.Value = (object?)person ?? DBNull.Value;
                faceState.Value = (int)state;
                face.ExecuteNonQuery();
            }

            foreach (long id in confirmedIds)
                Insert(id, FaceState.Confirmed, personId);
            foreach (long id in unconfirmedIds)
                Insert(id, FaceState.Unconfirmed, null);
            transaction.Commit();
        }

        PutFaceVectorsBatch(session, Model, vectors);
    }

    /// <summary>Escribe vectores directamente en `vectors.db` en una sola transacción.</summary>
    public static void PutFaceVectorsBatch(CollectionSession session, string modelId, IReadOnlyDictionary<long, float[]> vectors)
    {
        string path = Path.Combine(session.ArgosDir, "vectors.db");
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO face_vectors(face_id, model_id, vec) VALUES($id, $model, $vec) " +
            "ON CONFLICT(face_id, model_id) DO UPDATE SET vec = excluded.vec;";
        var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        var model = cmd.Parameters.Add("$model", SqliteType.Text);
        var vec = cmd.Parameters.Add("$vec", SqliteType.Blob);
        foreach ((long faceId, float[] vector) in vectors)
        {
            id.Value = faceId;
            model.Value = modelId;
            vec.Value = ToBytes(vector);
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>Vector unitario aleatorio.</summary>
    public static float[] Unit(Random random)
    {
        var vector = new float[Dim];
        for (int index = 0; index < Dim; index++)
            vector[index] = (float)Gaussian(random);
        return Normalize(vector);
    }

    /// <summary>Vector unitario alrededor de un centro con ruido gaussiano.</summary>
    public static float[] Around(Random random, float[] center, double noise)
    {
        var vector = new float[Dim];
        for (int index = 0; index < Dim; index++)
            vector[index] = center[index] + (float)(Gaussian(random) * noise);
        return Normalize(vector);
    }

    /// <summary>Vector unitario ortogonal a otro.</summary>
    public static float[] Orthogonal(Random random, float[] center)
    {
        float[] candidate = Unit(random);
        double dot = 0;
        for (int index = 0; index < Dim; index++)
            dot += (double)candidate[index] * center[index];

        var result = new float[Dim];
        for (int index = 0; index < Dim; index++)
            result[index] = (float)(candidate[index] - dot * center[index]);
        return Normalize(result);
    }

    /// <summary>Centro con la correlación pedida respecto de otro.</summary>
    public static float[] Combine(float[] center, float[] orthogonal, double correlation)
    {
        double other = Math.Sqrt(Math.Max(0, 1 - correlation * correlation));
        var result = new float[Dim];
        for (int index = 0; index < Dim; index++)
            result[index] = (float)(correlation * center[index] + other * orthogonal[index]);
        return Normalize(result);
    }

    /// <summary>Normaliza un vector L2 in situ.</summary>
    public static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (float value in vector)
            sum += (double)value * value;
        if (sum <= 0)
            return vector;

        float inverse = (float)(1.0 / Math.Sqrt(sum));
        for (int index = 0; index < vector.Length; index++)
            vector[index] *= inverse;
        return vector;
    }

    /// <summary>Similitud coseno entre dos vectores unitarios.</summary>
    public static double Cosine(float[] a, float[] b)
    {
        double sum = 0;
        for (int index = 0; index < a.Length; index++)
            sum += (double)a[index] * b[index];
        return sum;
    }

    private static double Gaussian(Random random)
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
