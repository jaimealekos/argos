using System.Globalization;
using Argos.Core.Geo;
using Argos.Core.Model;
using Argos.Core.Queries;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Qué datos borrables tiene una foto ahora mismo.</summary>
public sealed record PhotoMetadataPresence(bool HasDate, bool HasLocation, bool HasRating, bool GpsUnread);

public sealed partial class Catalog
{
    /// <summary>Estado GPS de una foto leída que no tiene coordenadas (el mismo que usa GpsReader).</summary>
    private const int GpsStateRead = 1;

    // ---------------------------------------------------------------- Fotos (escáner)

    /// <summary>Todas las fotos, incluidas las ausentes.</summary>
    public IReadOnlyList<Photo> GetPhotos()
    {
        var photos = new List<Photo>();
        using (var cmd = CreateCommand($"SELECT {PhotoColumns} FROM photos;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                photos.Add(ReadPhoto(reader));
        }
        photos.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.RelPath, b.RelPath));
        return photos;
    }

    /// <summary>Fotos de una carpeta, opcionalmente incluyendo subcarpetas.</summary>
    public IReadOnlyList<Photo> GetPhotosInFolder(long folderId, bool recursive)
    {
        string sql = recursive
            ? $"WITH RECURSIVE sub(id) AS (SELECT id FROM folders WHERE id = $id UNION ALL " +
              "SELECT f.id FROM folders f JOIN sub ON f.parent_id = sub.id) " +
              $"SELECT {PhotoColumns} FROM photos WHERE folder_id IN (SELECT id FROM sub);"
            : $"SELECT {PhotoColumns} FROM photos WHERE folder_id = $id;";

        var photos = new List<Photo>();
        using (var cmd = CreateCommand(sql))
        {
            cmd.Parameters.AddWithValue("$id", folderId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                photos.Add(ReadPhoto(reader));
        }
        photos.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.RelPath, b.RelPath));
        return photos;
    }

    /// <summary>Foto por id, o null.</summary>
    public Photo? GetPhoto(long id)
    {
        using var cmd = CreateCommand($"SELECT {PhotoColumns} FROM photos WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPhoto(reader) : null;
    }

    /// <summary>Foto por ruta relativa, o null.</summary>
    public Photo? GetPhotoByPath(string relPath)
    {
        using var cmd = CreateCommand($"SELECT {PhotoColumns} FROM photos WHERE rel_path = $p;");
        cmd.Parameters.AddWithValue("$p", relPath);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPhoto(reader) : null;
    }

    /// <summary>Inserta una foto nueva y devuelve su id. No es deshacible.</summary>
    public long InsertPhoto(NewPhoto p)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("""
            INSERT INTO photos(folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height,
                               orientation, user_rotation, taken, rating, pick, color, missing, added_utc)
            VALUES($folder, $name, $path, $size, $mtime, $hash, $width, $height, $orientation, 0, $taken, 0, 0, 0, 0, $added);
            """, scope.Transaction);
        cmd.Parameters.AddWithValue("$folder", p.FolderId);
        cmd.Parameters.AddWithValue("$name", p.FileName);
        cmd.Parameters.AddWithValue("$path", p.RelPath);
        cmd.Parameters.AddWithValue("$size", p.Size);
        cmd.Parameters.AddWithValue("$mtime", p.MtimeUtc);
        cmd.Parameters.AddWithValue("$hash", p.ContentHash);
        cmd.Parameters.AddWithValue("$width", p.Width);
        cmd.Parameters.AddWithValue("$height", p.Height);
        cmd.Parameters.AddWithValue("$orientation", p.Orientation);
        cmd.Parameters.AddWithValue("$taken", (object?)p.Taken ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$added", NowUtc());
        cmd.ExecuteNonQuery();
        long id = _connection.LastInsertId(scope.Transaction);
        scope.Commit();
        return id;
    }

    /// <summary>Actualiza los datos de fichero de una foto y la marca como presente.</summary>
    public void UpdatePhotoFile(long id, PhotoFileInfo f)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("""
            UPDATE photos SET size = $size, mtime_utc = $mtime, content_hash = $hash, width = $width, height = $height,
                              orientation = $orientation, taken = $taken, missing = 0, gps_state = 0
            WHERE id = $id;
            """, scope.Transaction);
        cmd.Parameters.AddWithValue("$size", f.Size);
        cmd.Parameters.AddWithValue("$mtime", f.MtimeUtc);
        cmd.Parameters.AddWithValue("$hash", f.ContentHash);
        cmd.Parameters.AddWithValue("$width", f.Width);
        cmd.Parameters.AddWithValue("$height", f.Height);
        cmd.Parameters.AddWithValue("$orientation", f.Orientation);
        cmd.Parameters.AddWithValue("$taken", (object?)f.Taken ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Mueve una foto de carpeta y ruta. No es deshacible.</summary>
    public void MovePhoto(long id, long folderId, string relPath, string fileName)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE photos SET folder_id = $folder, rel_path = $path, file_name = $name, missing = 0 WHERE id = $id;",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$folder", folderId);
        cmd.Parameters.AddWithValue("$path", relPath);
        cmd.Parameters.AddWithValue("$name", fileName);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Marca una foto como ausente o presente. No es deshacible.</summary>
    public void SetMissing(long id, bool missing)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("UPDATE photos SET missing = $missing WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$missing", missing ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Guarda la huella perceptual de una foto. No es deshacible.</summary>
    public void SetPHash(long id, long phash)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("UPDATE photos SET phash = $phash WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$phash", phash);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Borra una foto con sus caras, grabaciones y análisis. No es deshacible.</summary>
    public void DeletePhoto(long id)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using (var clearFolderCover = CreateCommand(
            "UPDATE folders SET cover_photo_id = NULL WHERE cover_photo_id = $id;", scope.Transaction))
        {
            clearFolderCover.Parameters.AddWithValue("$id", id);
            clearFolderCover.ExecuteNonQuery();
        }
        using (var clearPersonCover = CreateCommand(
            "UPDATE people SET cover_face_id = NULL, cover_x = NULL, cover_y = NULL, cover_w = NULL, cover_h = NULL " +
            "WHERE cover_face_id IN (SELECT id FROM faces WHERE photo_id = $id);",
            scope.Transaction))
        {
            clearPersonCover.Parameters.AddWithValue("$id", id);
            clearPersonCover.ExecuteNonQuery();
        }
        foreach (string table in new[] { "faces", "recordings", "analysis" })
        {
            using var cmd = CreateCommand($"DELETE FROM {table} WHERE photo_id = $id;", scope.Transaction);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = CreateCommand("DELETE FROM metadata_dirty WHERE photo_id = $id;", scope.Transaction))
        {
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = CreateCommand("DELETE FROM photos WHERE id = $id;", scope.Transaction))
        {
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        scope.Commit();
    }

    // ---------------------------------------------------------------- Ediciones de usuario (deshacibles)

    /// <summary>Fija las estrellas (0..5) de varias fotos.</summary>
    public void SetRating(IReadOnlyCollection<long> photoIds, int rating)
    {
        if (rating is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "La valoración debe estar entre 0 y 5.");
        EditPhotos(photoIds, "rating", (long)rating, $"Estrellas en {CountLabel(photoIds.Count, "foto", "fotos")}");
    }

    /// <summary>Fija la decisión del usuario sobre varias fotos.</summary>
    public void SetPick(IReadOnlyCollection<long> photoIds, Pick pick) =>
        EditPhotos(photoIds, "pick", (long)(int)pick, $"Escoger en {CountLabel(photoIds.Count, "foto", "fotos")}");

    /// <summary>Fija la etiqueta de color de varias fotos.</summary>
    public void SetColor(IReadOnlyCollection<long> photoIds, ColorLabel color) =>
        EditPhotos(photoIds, "color", (long)(int)color, $"Color en {CountLabel(photoIds.Count, "foto", "fotos")}");

    /// <summary>Fija la rotación del usuario (0, 90, 180 o 270 grados) de varias fotos.</summary>
    public void SetUserRotation(IReadOnlyCollection<long> photoIds, int degrees)
    {
        if (degrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "La rotación debe ser 0, 90, 180 o 270.");
        EditPhotos(photoIds, "user_rotation", (long)degrees, $"Rotación en {CountLabel(photoIds.Count, "foto", "fotos")}");
    }

    /// <summary>Fija la nota de texto de una foto.</summary>
    public void SetPhotoNote(long photoId, string? note) =>
        EditPhotos(new[] { photoId }, "note", note, "Nota de foto");

    /// <summary>Fija el lugar de varias fotos.</summary>
    public void SetPhotoPlace(IReadOnlyCollection<long> photoIds, long? placeId) =>
        EditPhotos(photoIds, "place_id", placeId, $"Lugar en {CountLabel(photoIds.Count, "foto", "fotos")}");

    /// <summary>Fija la fecha ISO de una foto. Deshacible.</summary>
    public void SetTaken(long photoId, string? taken) =>
        EditPhotos(new[] { photoId }, "taken", taken, "Fecha de foto");

    /// <summary>Fija la fecha ISO de varias fotos en un solo paso de deshacer.</summary>
    public void SetTaken(IReadOnlyCollection<long> photoIds, string? taken) =>
        EditPhotos(photoIds, "taken", taken, $"Fecha en {CountLabel(photoIds.Count, "foto", "fotos")}");

    /// <summary>Guarda la posición GPS leída de una foto y la marca como leída.</summary>
    public void SetLocation(long photoId, double? lat, double? lon)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE photos SET lat = $lat, lon = $lon, gps_state = $stateRead WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$lat", (object?)lat ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lon", (object?)lon ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stateRead", GpsStateRead);
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Fija el estado de lectura GPS; lat/lon nulos lo dejan sin coordenadas.</summary>
    internal void SetGpsState(long photoId, int state, double? lat = null, double? lon = null)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE photos SET lat = $lat, lon = $lon, gps_state = $state WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$lat", (object?)lat ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lon", (object?)lon ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Qué datos borrables tiene cada foto, para decidir qué grupos se pueden apagar.</summary>
    public IReadOnlyDictionary<long, PhotoMetadataPresence> GetMetadataPresence(IReadOnlyCollection<long> photoIds)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));

        var result = new Dictionary<long, PhotoMetadataPresence>(photoIds.Count);
        foreach (long[] chunk in Chunks(Distinct(photoIds)))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText =
                "SELECT id, taken, lat, lon, rating, pick, color, gps_state FROM photos WHERE id IN (" +
                BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                bool hasDate = !reader.IsDBNull(1) && !string.IsNullOrWhiteSpace(reader.GetString(1));
                bool hasLocation = !reader.IsDBNull(2) && !reader.IsDBNull(3);
                bool hasRating = reader.GetInt32(4) != 0 || reader.GetInt32(5) != 0 || reader.GetInt32(6) != 0;
                bool gpsUnread = reader.GetInt32(7) == 0;
                result[id] = new PhotoMetadataPresence(hasDate, hasLocation, hasRating, gpsUnread);
            }
        }

        return result;
    }

    /// <summary>
    /// Borra en el catálogo los grupos indicados de varias fotos en una sola transacción. La
    /// valoración deja la foto marcada en la cola para que el fichero se reescriba.
    /// </summary>
    public void ClearMetadata(IReadOnlyCollection<long> photoIds, bool date, bool location, bool rating)
    {
        EnsureWritable();
        if (photoIds.Count == 0)
            return;

        var sets = new List<string>(4);
        if (date)
            sets.Add("taken = NULL");
        if (location)
        {
            sets.Add("lat = NULL");
            sets.Add("lon = NULL");
            sets.Add("gps_state = $stateRead");
        }
        if (rating)
            sets.Add("rating = 0, pick = 0, color = 0");
        if (sets.Count == 0)
            return;

        long[] ids = Distinct(photoIds);
        using var scope = BeginWrite();
        foreach (long id in ids)
        {
            using var cmd = CreateCommand(
                $"UPDATE photos SET {string.Join(", ", sets)} WHERE id = $id;", scope.Transaction);
            if (location)
                cmd.Parameters.AddWithValue("$stateRead", GpsStateRead);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        scope.Commit();
    }

    // ---------------------------------------------------------------- Cola de metadatos

    /// <summary>Fotos con la ubicación pendiente de leer (gps_state = 0).</summary>
    public int CountPhotosWithoutGps()
    {
        if (!_hasMetadataV2)
            return 0;

        using var cmd = CreateCommand("SELECT COUNT(*) FROM photos WHERE gps_state = 0 AND missing = 0;");
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Ids de fotos con GPS sin leer.</summary>
    internal IReadOnlyList<long> GetPhotosWithoutGps()
    {
        if (!_hasMetadataV2)
            return Array.Empty<long>();

        var ids = new List<long>();
        using var cmd = CreateCommand("SELECT id FROM photos WHERE gps_state = 0 AND missing = 0 ORDER BY id;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>Fotos pendientes de escribir sus metadatos, de la más antigua a la más reciente.</summary>
    internal IReadOnlyList<(long PhotoId, long Rev)> GetMetadataDirtyBatch(int limit)
    {
        if (!_hasMetadataV2)
            return Array.Empty<(long, long)>();

        var rows = new List<(long, long)>();
        using var cmd = CreateCommand(
            "SELECT photo_id, rev FROM metadata_dirty WHERE attempts < 5 ORDER BY since_utc, photo_id LIMIT $limit;");
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add((reader.GetInt64(0), reader.GetInt64(1)));
        return rows;
    }

    /// <summary>Filas pendientes de escribir que aún se reintentan.</summary>
    internal int GetMetadataDirtyCount()
    {
        if (!_hasMetadataV2)
            return 0;

        using var cmd = CreateCommand("SELECT COUNT(*) FROM metadata_dirty WHERE attempts < 5;");
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Saca una foto de la cola tras escribirla con éxito.</summary>
    internal void CompleteMetadata(long photoId, long rev)
    {
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "DELETE FROM metadata_dirty WHERE photo_id = $id AND rev = $rev;", scope.Transaction);
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.Parameters.AddWithValue("$rev", rev);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Anota un fallo de escritura y suma un intento; a los 5 deja de reintentarse.</summary>
    internal void FailMetadata(long photoId, string error)
    {
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE metadata_dirty SET attempts = attempts + 1, last_error = $error WHERE photo_id = $id;",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$error", error);
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Marca una foto como no escribible: sin más reintentos y con el motivo guardado.</summary>
    internal void RejectMetadata(long photoId, string error)
    {
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE metadata_dirty SET attempts = 5, last_error = $error WHERE photo_id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$error", error);
        cmd.Parameters.AddWithValue("$id", photoId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Actualiza el estado de fichero tras escribirlo para que el escáner no lo vea cambiado.</summary>
    internal void UpdatePhotoAfterMetadataWrite(long photoId, long size, long mtimeUtc, string contentHash)
    {
        using var scope = BeginWrite();
        using (var cmd = CreateCommand(
            "UPDATE photos SET size = $size, mtime_utc = $mtime, content_hash = $hash WHERE id = $id;",
            scope.Transaction))
        {
            cmd.Parameters.AddWithValue("$size", size);
            cmd.Parameters.AddWithValue("$mtime", mtimeUtc);
            cmd.Parameters.AddWithValue("$hash", contentHash);
            cmd.Parameters.AddWithValue("$id", photoId);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = CreateCommand(
            "UPDATE analysis SET content_hash = $hash WHERE photo_id = $id;", scope.Transaction))
        {
            cmd.Parameters.AddWithValue("$hash", contentHash);
            cmd.Parameters.AddWithValue("$id", photoId);
            cmd.ExecuteNonQuery();
        }
        scope.Commit();
    }

    /// <summary>Fija la nota de texto de una carpeta.</summary>
    public void SetFolderNote(long folderId, string? note) =>
        EditFolders(folderId, "note", note, "Nota de carpeta");

    /// <summary>Fija la foto de portada de una carpeta (null = primera foto).</summary>
    public void SetFolderCover(long folderId, long? photoId) =>
        EditFolders(folderId, "cover_photo_id", photoId, "Portada de carpeta");

    /// <summary>Fija el lugar de una carpeta.</summary>
    public void SetFolderPlace(long folderId, long? placeId) =>
        EditFolders(folderId, "place_id", placeId, "Lugar de carpeta");

    /// <summary>Portada efectiva: la elegida o la primera foto natural, también de subcarpetas.</summary>
    public long? GetEffectiveCover(long folderId)
    {
        object? cover = ReadColumn("folders", "id", folderId, "cover_photo_id");
        if (cover is long chosen)
            return chosen;

        long? direct = FirstNaturalPhotoId(
            "SELECT id, rel_path FROM photos WHERE folder_id = $id AND missing = 0;", folderId);
        if (direct is not null)
            return direct;

        return FirstNaturalPhotoId(
            "WITH RECURSIVE sub(id) AS (SELECT id FROM folders WHERE id = $id UNION ALL " +
            "SELECT f.id FROM folders f JOIN sub ON f.parent_id = sub.id) " +
            "SELECT p.id, p.rel_path FROM photos p JOIN sub ON p.folder_id = sub.id WHERE p.missing = 0;", folderId);
    }

    // ---------------------------------------------------------------- Mapa

    /// <summary>Puntos con GPS de la colección, respetando el filtro si se indica.</summary>
    public IReadOnlyList<GeoPoint> GetGeoPoints(PhotoFilter? filter)
    {
        if (!_hasMetadataV2)
            return Array.Empty<GeoPoint>();

        filter ??= new PhotoFilter { IncludeMissing = false };
        using var cmd = CreateCommand(string.Empty);
        string where = PhotoFilterSql.BuildWhere(this, filter, cmd);
        cmd.CommandText = "SELECT p.id, p.lat, p.lon, p.rating, p.pick, p.taken FROM photos p JOIN folders fo ON fo.id = p.folder_id " +
            "WHERE p.lat IS NOT NULL AND p.lon IS NOT NULL AND p.missing = 0 AND (" + where + ");";

        var points = new List<GeoPoint>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            double lat = reader.GetDouble(1);
            double lon = reader.GetDouble(2);
            int rating = reader.GetInt32(3);
            Pick pick = (Pick)reader.GetInt32(4);
            string? taken = reader.IsDBNull(5) ? null : reader.GetString(5);
            points.Add(new GeoPoint(id, lat, lon, RankOf(rating, pick, taken)));
        }
        return points;
    }

    /// <summary>
    /// Prioridad de una foto en el mapa: estrellas, luego escoger (aceptada &gt; pendiente &gt;
    /// sin escoger &gt; rechazada) y, por último, la fecha más reciente. Sin saturación.
    /// </summary>
    private static long RankOf(int rating, Pick pick, string? taken)
    {
        long seconds = 0;
        if (!string.IsNullOrWhiteSpace(taken) &&
            DateTime.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
        {
            seconds = (long)(date - DateTime.UnixEpoch).TotalSeconds;
        }

        long pickOrder = pick switch
        {
            Pick.Accepted => 3,
            Pick.Pending => 2,
            Pick.None => 1,
            Pick.Rejected => 0,
            _ => 0,
        };

        return Math.Clamp(rating, 0, 5) * 10_000_000_000_000_000L
            + pickOrder * 1_000_000_000_000_000L
            + seconds;
    }

    private void EditPhotos(IReadOnlyCollection<long> photoIds, string column, object? value, string description)
    {
        EnsureWritable();
        if (photoIds.Count == 0)
            return;
        long[] ids = Distinct(photoIds);

        Dictionary<long, object?> previous;
        using (var scope = BeginWrite())
        {
            previous = ReadPhotoColumns(ids, column, scope.Transaction);
            foreach (long id in ids)
                ApplyColumn("photos", "id", id, column, value, scope.Transaction);
            scope.Commit();
        }

        var applied = ids.ToDictionary(id => id, _ => value);
        _undo.Push(description,
            () => ApplyColumns("photos", "id", previous, column),
            () => ApplyColumns("photos", "id", applied, column));
    }

    private void EditFolders(long folderId, string column, object? value, string description)
    {
        EnsureWritable();
        object? previous;
        using (var scope = BeginWrite())
        {
            previous = ReadColumn("folders", "id", folderId, column, scope.Transaction);
            ApplyColumn("folders", "id", folderId, column, value, scope.Transaction);
            scope.Commit();
        }

        _undo.Push(description,
            () => ApplyColumn("folders", "id", folderId, column, previous),
            () => ApplyColumn("folders", "id", folderId, column, value));
    }
}
