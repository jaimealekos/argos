using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    // ---------------------------------------------------------------- Grabaciones

    /// <summary>Grabaciones de una foto.</summary>
    public IReadOnlyList<Recording> GetRecordings(long photoId)
    {
        var recordings = new List<Recording>();
        using var cmd = CreateCommand($"SELECT {RecordingColumns} FROM recordings WHERE photo_id = $id;");
        cmd.Parameters.AddWithValue("$id", photoId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            recordings.Add(ReadRecording(reader));
        return recordings;
    }

    /// <summary>Añade una grabación. Deshacible; deshacer no borra el fichero.</summary>
    public long AddRecording(long photoId, string fileName, int durationMs, long? createdUtc = null)
    {
        EnsureWritable();
        long id;
        Recording created;
        long stamp = createdUtc ?? NowUtc();
        using (var scope = BeginWrite())
        {
            using (var cmd = CreateCommand(
                "INSERT INTO recordings(photo_id, file_name, duration_ms, created_utc) VALUES($photo, $name, $duration, $created);",
                scope.Transaction))
            {
                cmd.Parameters.AddWithValue("$photo", photoId);
                cmd.Parameters.AddWithValue("$name", fileName);
                cmd.Parameters.AddWithValue("$duration", durationMs);
                cmd.Parameters.AddWithValue("$created", stamp);
                cmd.ExecuteNonQuery();
            }
            id = _connection.LastInsertId(scope.Transaction);
            scope.Commit();
            created = new Recording(id, photoId, fileName, durationMs, stamp);
        }

        _undo.Push("Añadir grabación",
            () => DeleteRecordingRow(id),
            () => InsertRecordingRow(created));
        return id;
    }

    /// <summary>Borra una grabación. Deshacible; deshacer no restaura el fichero.</summary>
    public void DeleteRecording(long id)
    {
        EnsureWritable();
        Recording? recording = GetRecording(id) ?? throw new InvalidOperationException($"No existe la grabación {id}.");
        DeleteRecordingRow(id);
        _undo.Push("Borrar grabación",
            () => InsertRecordingRow(recording),
            () => DeleteRecordingRow(id));
    }

    /// <summary>Grabación por id, o null si no existe.</summary>
    public Recording? GetRecording(long id)
    {
        using var cmd = CreateCommand($"SELECT {RecordingColumns} FROM recordings WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadRecording(reader) : null;
    }

    /// <summary>Todas las grabaciones, por hora de comienzo.</summary>
    public IReadOnlyList<Recording> GetAllRecordings()
    {
        var recordings = new List<Recording>();
        using var cmd = CreateCommand($"SELECT {RecordingColumns} FROM recordings ORDER BY created_utc, id;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            recordings.Add(ReadRecording(reader));
        return recordings;
    }

    /// <summary>Grabaciones con la ruta relativa de su foto y la de su carpeta.</summary>
    public IReadOnlyList<(Recording Recording, string PhotoRelPath, string FolderRelPath)> GetRecordingRows()
    {
        var rows = new List<(Recording, string, string)>();
        using var cmd = CreateCommand(
            $"SELECT {RecordingColumnsAliased}, p.rel_path, f.rel_path FROM recordings r " +
            "LEFT JOIN photos p ON p.id = r.photo_id LEFT JOIN folders f ON f.id = p.folder_id " +
            "ORDER BY r.created_utc, r.id;");
        using var reader = cmd.ExecuteReader();
        int pathIndex = _hasAudioNotes ? 12 : 5;
        while (reader.Read())
            rows.Add((ReadRecording(reader),
                reader.IsDBNull(pathIndex) ? string.Empty : reader.GetString(pathIndex),
                reader.IsDBNull(pathIndex + 1) ? string.Empty : reader.GetString(pathIndex + 1)));
        return rows;
    }

    /// <summary>Fija el título de una grabación; null lo deja sin título. No es deshacible.</summary>
    public void SetRecordingTitle(long id, string? title)
    {
        EnsureWritable();
        ApplyColumn("recordings", "id", id, "title", title);
    }

    /// <summary>Fija la hora en que se escuchó una grabación. No es deshacible.</summary>
    public void SetRecordingListened(long id, long? listenedUtc)
    {
        EnsureWritable();
        ApplyColumn("recordings", "id", id, "listened_utc", listenedUtc);
    }

    /// <summary>Mueve una grabación a otra foto. No es deshacible.</summary>
    public void SetRecordingPhoto(long id, long photoId)
    {
        EnsureWritable();
        ApplyColumn("recordings", "id", id, "photo_id", photoId);
    }

    /// <summary>Fija la sesión de entrevista de una grabación. No es deshacible.</summary>
    public void SetRecordingSession(long id, long? sessionId)
    {
        EnsureWritable();
        ApplyColumn("recordings", "id", id, "session_id", sessionId);
    }

    /// <summary>Segmentos de transcripción de una grabación, por tiempo.</summary>
    public IReadOnlyList<TranscriptSegment> GetTranscriptSegments(long recordingId)
    {
        if (!_hasAudioNotes)
            return Array.Empty<TranscriptSegment>();

        var segments = new List<TranscriptSegment>();
        using var cmd = CreateCommand(
            "SELECT start_ms, end_ms, text FROM transcript_segments WHERE recording_id = $id ORDER BY start_ms;");
        cmd.Parameters.AddWithValue("$id", recordingId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            segments.Add(new TranscriptSegment(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2)));
        return segments;
    }

    /// <summary>Reemplaza los segmentos de transcripción de una grabación. No es deshacible.</summary>
    public void ReplaceTranscriptSegments(long recordingId, IReadOnlyList<TranscriptSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        EnsureWritable();
        using var scope = BeginWrite();
        using (var delete = CreateCommand("DELETE FROM transcript_segments WHERE recording_id = $id;", scope.Transaction))
        {
            delete.Parameters.AddWithValue("$id", recordingId);
            delete.ExecuteNonQuery();
        }

        foreach (TranscriptSegment segment in segments)
        {
            using var insert = CreateCommand(
                "INSERT INTO transcript_segments(recording_id, start_ms, end_ms, text) VALUES($id, $start, $end, $text);",
                scope.Transaction);
            insert.Parameters.AddWithValue("$id", recordingId);
            insert.Parameters.AddWithValue("$start", segment.StartMs);
            insert.Parameters.AddWithValue("$end", segment.EndMs);
            insert.Parameters.AddWithValue("$text", segment.Text);
            insert.ExecuteNonQuery();
        }
        scope.Commit();
    }

    /// <summary>
    /// Guarda el resultado de una transcripción y reemplaza sus segmentos en una transacción.
    /// Devuelve false si la grabación ya no existe. No es deshacible.
    /// </summary>
    public bool SetTranscriptResult(long recordingId, TranscriptState state, string? text, string model,
        IReadOnlyList<TranscriptSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        EnsureWritable();
        using var scope = BeginWrite();
        using (var exists = CreateCommand("SELECT 1 FROM recordings WHERE id = $id;", scope.Transaction))
        {
            exists.Parameters.AddWithValue("$id", recordingId);
            if (exists.ExecuteScalar() is null)
                return false;
        }

        using (var delete = CreateCommand("DELETE FROM transcript_segments WHERE recording_id = $id;", scope.Transaction))
        {
            delete.Parameters.AddWithValue("$id", recordingId);
            delete.ExecuteNonQuery();
        }

        foreach (TranscriptSegment segment in segments)
        {
            using var insert = CreateCommand(
                "INSERT INTO transcript_segments(recording_id, start_ms, end_ms, text) VALUES($id, $start, $end, $text);",
                scope.Transaction);
            insert.Parameters.AddWithValue("$id", recordingId);
            insert.Parameters.AddWithValue("$start", segment.StartMs);
            insert.Parameters.AddWithValue("$end", segment.EndMs);
            insert.Parameters.AddWithValue("$text", segment.Text);
            insert.ExecuteNonQuery();
        }

        using (var update = CreateCommand(
            "UPDATE recordings SET transcript_state = $state, transcript_text = $text, " +
            "transcript_model = $model, transcript_error = NULL WHERE id = $id;", scope.Transaction))
        {
            update.Parameters.AddWithValue("$state", (int)state);
            update.Parameters.AddWithValue("$text", (object?)text ?? DBNull.Value);
            update.Parameters.AddWithValue("$model", model);
            update.Parameters.AddWithValue("$id", recordingId);
            update.ExecuteNonQuery();
        }

        scope.Commit();
        return true;
    }

    /// <summary>Marca una transcripción fallida con su mensaje. No es deshacible.</summary>
    public void SetTranscriptFailure(long recordingId, string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE recordings SET transcript_state = 2, transcript_error = $error WHERE id = $id;",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$id", recordingId);
        cmd.Parameters.AddWithValue("$error", error);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Devuelve una transcripción fallida a pendiente para reintentarla. No es deshacible.</summary>
    public void SetTranscriptPending(long recordingId)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE recordings SET transcript_state = 0, transcript_error = NULL WHERE id = $id;",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$id", recordingId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Grabaciones pendientes de transcribir, de la más reciente a la más antigua.</summary>
    public IReadOnlyList<Recording> GetPendingTranscriptions()
    {
        if (!_hasAudioNotes)
            return Array.Empty<Recording>();

        var recordings = new List<Recording>();
        using var cmd = CreateCommand(
            $"SELECT {RecordingColumns} FROM recordings WHERE transcript_state = 0 ORDER BY created_utc DESC, id DESC;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            recordings.Add(ReadRecording(reader));
        return recordings;
    }

    /// <summary>
    /// Inserta una grabación completa (título, sesión, transcripción) y devuelve su id.
    /// No es deshacible.
    /// </summary>
    internal long InsertNewRecording(Recording r)
    {
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "INSERT INTO recordings(photo_id, file_name, duration_ms, created_utc, title, session_id, " +
            "listened_utc, transcript_state, transcript_text, transcript_model, transcript_error) " +
            "VALUES($photo, $name, $duration, $created, $title, $session, $listened, $state, $text, $model, $error);",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$photo", r.PhotoId);
        cmd.Parameters.AddWithValue("$name", r.FileName);
        cmd.Parameters.AddWithValue("$duration", r.DurationMs);
        cmd.Parameters.AddWithValue("$created", r.CreatedUtc);
        cmd.Parameters.AddWithValue("$title", (object?)r.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$session", (object?)r.SessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$listened", (object?)r.ListenedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)r.TranscriptState);
        cmd.Parameters.AddWithValue("$text", (object?)r.TranscriptText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$model", (object?)r.TranscriptModel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)r.TranscriptError ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        long id = _connection.LastInsertId(scope.Transaction);
        scope.Commit();
        return id;
    }

    internal void InsertRecordingRow(Recording r, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand(
            "INSERT INTO recordings(id, photo_id, file_name, duration_ms, created_utc, title, session_id, " +
            "listened_utc, transcript_state, transcript_text, transcript_model, transcript_error) " +
            "VALUES($id, $photo, $name, $duration, $created, $title, $session, $listened, $state, $text, $model, $error);",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.Parameters.AddWithValue("$photo", r.PhotoId);
        cmd.Parameters.AddWithValue("$name", r.FileName);
        cmd.Parameters.AddWithValue("$duration", r.DurationMs);
        cmd.Parameters.AddWithValue("$created", r.CreatedUtc);
        cmd.Parameters.AddWithValue("$title", (object?)r.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$session", (object?)r.SessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$listened", (object?)r.ListenedUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)r.TranscriptState);
        cmd.Parameters.AddWithValue("$text", (object?)r.TranscriptText ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$model", (object?)r.TranscriptModel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)r.TranscriptError ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    internal void DeleteRecordingRow(long id, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("DELETE FROM recordings WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    // ---------------------------------------------------------------- Análisis

    /// <summary>Marca una foto como analizada para una tarea y modelo. No es deshacible.</summary>
    public void MarkAnalyzed(long photoId, string task, string modelId, string contentHash)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "INSERT INTO analysis(photo_id, task, model_id, content_hash, done_utc) VALUES($photo, $task, $model, $hash, $done) " +
            "ON CONFLICT(photo_id, task) DO UPDATE SET model_id = excluded.model_id, " +
            "content_hash = excluded.content_hash, done_utc = excluded.done_utc;", scope.Transaction);
        cmd.Parameters.AddWithValue("$photo", photoId);
        cmd.Parameters.AddWithValue("$task", task);
        cmd.Parameters.AddWithValue("$model", modelId);
        cmd.Parameters.AddWithValue("$hash", contentHash);
        cmd.Parameters.AddWithValue("$done", NowUtc());
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Indica si la foto está analizada con ese modelo y el hash actual.</summary>
    public bool IsAnalyzed(long photoId, string task, string modelId, string contentHash)
    {
        using var cmd = CreateCommand(
            "SELECT COUNT(*) FROM analysis WHERE photo_id = $photo AND task = $task AND model_id = $model AND content_hash = $hash;");
        cmd.Parameters.AddWithValue("$photo", photoId);
        cmd.Parameters.AddWithValue("$task", task);
        cmd.Parameters.AddWithValue("$model", modelId);
        cmd.Parameters.AddWithValue("$hash", contentHash);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>Fotos analizadas con el hash de contenido actual.</summary>
    public IReadOnlySet<long> AnalyzedPhotoIds(string task, string modelId)
    {
        var ids = new HashSet<long>();
        using var cmd = CreateCommand(
            "SELECT a.photo_id FROM analysis a JOIN photos p ON p.id = a.photo_id " +
            "WHERE a.task = $task AND a.model_id = $model AND a.content_hash = p.content_hash;");
        cmd.Parameters.AddWithValue("$task", task);
        cmd.Parameters.AddWithValue("$model", modelId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>Modelo de caras más usado en los análisis de caras, o null si no hay ninguno.</summary>
    public string? GetFaceAnalysisModel()
    {
        using var cmd = CreateCommand(
            "SELECT model_id FROM analysis WHERE task = 'faces' GROUP BY model_id ORDER BY COUNT(*) DESC, model_id LIMIT 1;");
        return cmd.ExecuteScalar() as string;
    }

    // ---------------------------------------------------------------- Filtros guardados

    /// <summary>Filtros guardados ordenados por nombre.</summary>
    public IReadOnlyList<(long Id, string Name, string Json)> GetSavedFilters()
    {
        var filters = new List<(long, string, string)>();
        using (var cmd = CreateCommand("SELECT id, name, json FROM saved_filters;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                filters.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        }
        filters.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.Item2, b.Item2));
        return filters;
    }

    /// <summary>Guarda un filtro; sobrescribe si el nombre ya existe.</summary>
    public long SaveFilter(string name, string json)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using (var cmd = CreateCommand(
            "INSERT INTO saved_filters(name, json) VALUES($name, $json) " +
            "ON CONFLICT(name) DO UPDATE SET json = excluded.json;", scope.Transaction))
        {
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.ExecuteNonQuery();
        }

        long id;
        using (var select = CreateCommand("SELECT id FROM saved_filters WHERE name = $name;", scope.Transaction))
        {
            select.Parameters.AddWithValue("$name", name);
            id = (long)select.ExecuteScalar()!;
        }
        scope.Commit();
        return id;
    }

    /// <summary>Borra un filtro guardado.</summary>
    public void DeleteSavedFilter(long id)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("DELETE FROM saved_filters WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }
}
