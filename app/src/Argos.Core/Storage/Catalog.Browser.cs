using System.Globalization;
using Argos.Core.Model;

namespace Argos.Core.Storage;

/// <summary>Resumen ligero de una foto para las insignias de la rejilla, sin bitmap ni detalle.</summary>
public sealed record PhotoSummary(string FileName, int Rating, Pick Pick, ColorLabel Color,
    bool HasNote, bool HasAudio, int AudioCount, int FaceCount, bool HasUnnamedFaces);

public sealed partial class Catalog
{
    /// <summary>Número total de fotos de la colección, incluidas las ausentes.</summary>
    public int CountPhotos()
    {
        using var cmd = CreateCommand("SELECT COUNT(*) FROM photos;");
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Fotos indicadas, en una tanda de consultas, indexadas por identificador.</summary>
    public IReadOnlyDictionary<long, Photo> GetPhotosByIds(IReadOnlyCollection<long> photoIds)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));

        var photos = new Dictionary<long, Photo>(photoIds.Count);
        if (photoIds.Count == 0)
            return photos;

        foreach (long[] chunk in Chunks(Distinct(photoIds)))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = $"SELECT {PhotoColumns} FROM photos WHERE id IN (" + BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Photo photo = ReadPhoto(reader);
                photos[photo.Id] = photo;
            }
        }

        return photos;
    }

    /// <summary>
    /// Resúmenes de las fotos indicadas con tres tandas de consultas (fotos, caras y grabaciones),
    /// ambas troceadas en lotes de <c>BatchSize</c>. Pensado para cargar los atributos de las
    /// celdas visibles de la rejilla sin una consulta por foto.
    /// </summary>
    public IReadOnlyDictionary<long, PhotoSummary> GetPhotoSummaries(IReadOnlyCollection<long> photoIds)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));

        var result = new Dictionary<long, PhotoSummary>(photoIds.Count);
        if (photoIds.Count == 0)
            return result;

        long[] ids = Distinct(photoIds);

        var baseRows = new Dictionary<long, (string FileName, int Rating, Pick Pick, ColorLabel Color, bool HasNote)>(ids.Length);
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = "SELECT id, file_name, rating, pick, color, note FROM photos WHERE id IN (" +
                BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                baseRows[reader.GetInt64(0)] = (reader.GetString(1), reader.GetInt32(2), (Pick)reader.GetInt32(3),
                    (ColorLabel)reader.GetInt32(4), !reader.IsDBNull(5) && !string.IsNullOrWhiteSpace(reader.GetString(5)));
            }
        }

        var faceCounts = new Dictionary<long, int>();
        var unnamed = new HashSet<long>();
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = "SELECT photo_id, state FROM faces WHERE photo_id IN (" + BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long photoId = reader.GetInt64(0);
                faceCounts[photoId] = faceCounts.TryGetValue(photoId, out int count) ? count + 1 : 1;
                if ((FaceState)reader.GetInt32(1) == FaceState.Unconfirmed)
                    unnamed.Add(photoId);
            }
        }

        var audioCounts = new Dictionary<long, int>();
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = "SELECT photo_id, COUNT(*) FROM recordings WHERE photo_id IN (" +
                BindLongs(cmd, chunk, "$id") + ") GROUP BY photo_id;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                audioCounts[reader.GetInt64(0)] = reader.GetInt32(1);
        }

        foreach (long id in ids)
        {
            if (!baseRows.TryGetValue(id, out (string FileName, int Rating, Pick Pick, ColorLabel Color, bool HasNote) row))
                continue;

            int audioCount = audioCounts.GetValueOrDefault(id);
            result[id] = new PhotoSummary(row.FileName, row.Rating, row.Pick, row.Color,
                row.HasNote, audioCount > 0, audioCount,
                faceCounts.TryGetValue(id, out int faces) ? faces : 0, unnamed.Contains(id));
        }

        return result;
    }

    /// <summary>
    /// Fecha de toma (ISO) de las fotos indicadas, indexada por identificador; solo lee esa columna
    /// para resolver la fecha efectiva de la cabecera sin cargar la foto entera.
    /// </summary>
    public IReadOnlyDictionary<long, string?> GetTakenByIds(IReadOnlyCollection<long> photoIds)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));

        var result = new Dictionary<long, string?>(photoIds.Count);
        if (photoIds.Count == 0)
            return result;

        foreach (long[] chunk in Chunks(Distinct(photoIds)))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = "SELECT id, taken FROM photos WHERE id IN (" + BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                result[reader.GetInt64(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        }

        return result;
    }
}
