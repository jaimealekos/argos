using System.Globalization;
using System.Text;
using Argos.Core.Collections;
using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    /// <summary>Caras de una foto.</summary>
    public IReadOnlyList<Face> GetFacesForPhoto(long photoId)
    {
        var faces = new List<Face>();
        using var cmd = CreateCommand($"SELECT {FaceColumns} FROM faces WHERE photo_id = $id;");
        cmd.Parameters.AddWithValue("$id", photoId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            faces.Add(ReadFace(reader));
        return faces;
    }

    /// <summary>Caras que cumplen un filtro.</summary>
    public IReadOnlyList<Face> GetFaces(FaceQuery q)
    {
        if (q.PhotoIds is { Count: 0 })
            return Array.Empty<Face>();

        var sql = new StringBuilder($"SELECT {FaceColumns} FROM faces WHERE 1 = 1");
        var parameters = new List<(string Name, object Value)>();

        if (q.State is FaceState state)
        {
            sql.Append(" AND state = $state");
            parameters.Add(("$state", (int)state));
        }
        if (q.PersonId is long personId)
        {
            sql.Append(" AND person_id = $person");
            parameters.Add(("$person", personId));
        }
        if (q.HasPerson is bool hasPerson)
            sql.Append(hasPerson ? " AND person_id IS NOT NULL" : " AND person_id IS NULL");
        if (q.ClusterId is long clusterId)
        {
            sql.Append(" AND cluster_id = $cluster");
            parameters.Add(("$cluster", clusterId));
        }
        if (q.SuggestedPersonId is long suggestedPersonId)
        {
            sql.Append(" AND suggested_person_id = $suggested");
            parameters.Add(("$suggested", suggestedPersonId));
        }
        if (q.PhotoIds is { Count: > 0 } photoIds)
        {
            var names = new List<string>(photoIds.Count);
            int index = 0;
            foreach (long photoId in photoIds)
            {
                string name = "$photo" + index.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                parameters.Add((name, photoId));
                index++;
            }
            sql.Append(" AND photo_id IN (").Append(string.Join(", ", names)).Append(')');
        }

        var faces = new List<Face>();
        using var cmd = CreateCommand(sql.ToString());
        foreach ((string name, object value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            faces.Add(ReadFace(reader));
        return faces;
    }

    /// <summary>Cara por id, o null.</summary>
    public Face? GetFace(long id)
    {
        using var cmd = CreateCommand($"SELECT {FaceColumns} FROM faces WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadFace(reader) : null;
    }

    /// <summary>Inserta una cara; deshacible solo si su origen es manual.</summary>
    public long InsertFace(NewFace f)
    {
        EnsureWritable();
        long id;
        using (var scope = BeginWrite())
        {
            InsertFaceRow(f, scope.Transaction);
            id = _connection.LastInsertId(scope.Transaction);
            scope.Commit();
        }

        if (f.Source == FaceSource.Manual)
        {
            Face created = GetFace(id)!;
            _undo.Push("Añadir cara",
                () => DeleteFaceRow(id),
                () => InsertFaceRow(created));
        }
        return id;
    }

    /// <summary>Mueve el rectángulo de una cara. Deshacible.</summary>
    public void SetFaceRect(long faceId, NormRect r)
    {
        EnsureWritable();
        Face? face = GetFace(faceId) ?? throw new InvalidOperationException($"No existe la cara {faceId}.");
        NormRect old = face.Rect;

        UpdateFaceRect(faceId, r);
        _undo.Push("Mover cara",
            () => UpdateFaceRect(faceId, old),
            () => UpdateFaceRect(faceId, r));
    }

    /// <summary>Asigna varias caras a una persona confirmándolas. Deshacible.</summary>
    public void AssignFaces(IReadOnlyCollection<long> faceIds, long personId)
    {
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        long[] ids = Distinct(faceIds);
        var previous = SnapshotPersonState(ids);

        using (var scope = BeginWrite())
        {
            foreach (long id in ids)
                SetFaceSuggestionAndState(id, personId, FaceState.Confirmed, null, null, scope.Transaction);
            scope.Commit();
        }

        string name = GetPerson(personId)?.Name ?? personId.ToString(CultureInfo.InvariantCulture);
        _undo.Push($"Nombrar {CountLabel(ids.Length, "cara", "caras")} como {name}",
            () => ApplyPersonState(previous),
            () => ApplyPersonState(ids.ToDictionary(
                id => id,
                _ => (PersonId: (long?)personId, State: FaceState.Confirmed, SuggestedPersonId: (long?)null, SuggestedScore: (double?)null))));
    }

    /// <summary>Suelta varias caras: sin persona y sin confirmar. Deshacible.</summary>
    public void UnassignFaces(IReadOnlyCollection<long> faceIds)
    {
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        long[] ids = Distinct(faceIds);
        var previous = SnapshotPersonState(ids);

        using (var scope = BeginWrite())
        {
            foreach (long id in ids)
                SetFacePersonAndState(id, null, FaceState.Unconfirmed, scope.Transaction);
            scope.Commit();
        }

        _undo.Push($"Quitar nombre de {CountLabel(ids.Length, "cara", "caras")}",
            () => ApplyPersonState(previous),
            () => ApplyPersonState(ids.ToDictionary(
                id => id,
                id => (PersonId: (long?)null, State: FaceState.Unconfirmed,
                       SuggestedPersonId: previous[id].SuggestedPersonId, SuggestedScore: previous[id].SuggestedScore))));
    }

    /// <summary>Ignora varias caras. Deshacible.</summary>
    public void IgnoreFaces(IReadOnlyCollection<long> faceIds)
    {
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        long[] ids = Distinct(faceIds);
        var previous = SnapshotPersonState(ids);

        using (var scope = BeginWrite())
        {
            foreach (long id in ids)
                SetFaceSuggestionAndState(id, null, FaceState.Ignored,
                    previous[id].SuggestedPersonId, previous[id].SuggestedScore, scope.Transaction);
            scope.Commit();
        }

        _undo.Push($"Ignorar {CountLabel(ids.Length, "cara", "caras")}",
            () => ApplyPersonState(previous),
            () => ApplyPersonState(ids.ToDictionary(
                id => id,
                id => (PersonId: (long?)null, State: FaceState.Ignored,
                       SuggestedPersonId: previous[id].SuggestedPersonId, SuggestedScore: previous[id].SuggestedScore))));
    }

    /// <summary>Borra varias caras. Deshacible.</summary>
    public void DeleteFaces(IReadOnlyCollection<long> faceIds)
    {
        EnsureWritable();
        if (faceIds.Count == 0)
            return;
        long[] ids = Distinct(faceIds);
        Dictionary<long, Face> found = ReadFacesByIds(ids);
        var snapshot = ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
        List<(long PersonId, long FaceId, CoverCrop? Crop)> covers = ReadPersonCovers(ids);

        using (var scope = BeginWrite())
        {
            foreach (Face face in snapshot)
                DeleteFaceRow(face.Id, scope.Transaction);
            foreach ((long personId, _, _) in covers)
                ApplyPersonCover(personId, null, null, scope.Transaction);
            scope.Commit();
        }

        _undo.Push($"Borrar {CountLabel(snapshot.Count, "cara", "caras")}",
            () =>
            {
                using var scope = BeginWrite();
                foreach (Face face in snapshot)
                    InsertFaceRow(face, scope.Transaction);
                foreach ((long personId, long faceId, CoverCrop? crop) in covers)
                    ApplyPersonCover(personId, faceId, crop, scope.Transaction);
                scope.Commit();
            },
            () =>
            {
                using var scope = BeginWrite();
                foreach (Face face in snapshot)
                    DeleteFaceRow(face.Id, scope.Transaction);
                foreach ((long personId, _, _) in covers)
                    ApplyPersonCover(personId, null, null, scope.Transaction);
                scope.Commit();
            });
    }

    private List<(long PersonId, long FaceId, CoverCrop? Crop)> ReadPersonCovers(IReadOnlyCollection<long> faceIds)
    {
        var covers = new List<(long, long, CoverCrop?)>();
        foreach (long[] chunk in Chunks(faceIds))
        {
            using var cmd = CreateCommand(string.Empty);
            string columns = _hasPortraitCrop ? ", cover_x, cover_y, cover_w, cover_h" : string.Empty;
            cmd.CommandText = $"SELECT id, cover_face_id{columns} FROM people " +
                $"WHERE cover_face_id IN ({BindLongs(cmd, chunk, "$id")});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                covers.Add((reader.GetInt64(0), reader.GetInt64(1),
                    _hasPortraitCrop ? ReadCoverCrop(reader, 2) : null));
        }
        return covers;
    }

    /// <summary>Guarda las sugerencias de un lote de caras. No es deshacible.</summary>
    public void SetSuggestions(IReadOnlyCollection<FaceSuggestion> s)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        foreach (FaceSuggestion suggestion in s)
        {
            using var cmd = CreateCommand(
                "UPDATE faces SET suggested_person_id = $person, suggested_score = $score WHERE id = $id;", scope.Transaction);
            cmd.Parameters.AddWithValue("$person", (object?)suggestion.PersonId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$score", (object?)suggestion.Score ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", suggestion.FaceId);
            cmd.ExecuteNonQuery();
        }
        scope.Commit();
    }

    /// <summary>Guarda la agrupación de caras. No es deshacible.</summary>
    public void SetClusters(IReadOnlyDictionary<long, long?> faceToCluster)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        foreach ((long faceId, long? clusterId) in faceToCluster)
        {
            using var cmd = CreateCommand("UPDATE faces SET cluster_id = $cluster WHERE id = $id;", scope.Transaction);
            cmd.Parameters.AddWithValue("$cluster", (object?)clusterId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$id", faceId);
            cmd.ExecuteNonQuery();
        }
        scope.Commit();
    }

    /// <summary>Fija la cara de portada de una persona y su encuadre. Deshacible.</summary>
    public void SetPersonCover(long personId, long? faceId, CoverCrop? crop = null)
    {
        EnsureWritable();
        object? previousFace;
        CoverCrop? previousCrop;
        using (var scope = BeginWrite())
        {
            previousFace = ReadColumn("people", "id", personId, "cover_face_id", scope.Transaction);
            previousCrop = ReadPersonCoverCrop(personId, scope.Transaction);
            ApplyPersonCover(personId, faceId, crop, scope.Transaction);
            scope.Commit();
        }

        _undo.Push("Portada de persona",
            () => ApplyPersonCover(personId, previousFace as long?, previousCrop),
            () => ApplyPersonCover(personId, faceId, crop));
    }

    /// <summary>Encuadre guardado del retrato de una persona, o null si usa el recorte de la cara.</summary>
    public CoverCrop? GetPersonCoverCrop(long personId)
    {
        if (!_hasPortraitCrop)
            return null;

        using var cmd = CreateCommand(
            "SELECT cover_x, cover_y, cover_w, cover_h FROM people WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", personId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        return ReadCoverCrop(reader);
    }

    private CoverCrop? ReadPersonCoverCrop(long personId, SqliteTransaction? transaction)
    {
        if (!_hasPortraitCrop)
            return null;

        using var cmd = CreateCommand(
            "SELECT cover_x, cover_y, cover_w, cover_h FROM people WHERE id = $id;", transaction);
        cmd.Parameters.AddWithValue("$id", personId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadCoverCrop(reader) : null;
    }

    private static CoverCrop? ReadCoverCrop(SqliteDataReader reader, int start = 0)
    {
        if (reader.IsDBNull(start) || reader.IsDBNull(start + 1) ||
            reader.IsDBNull(start + 2) || reader.IsDBNull(start + 3))
        {
            return null;
        }

        var crop = new CoverCrop(
            reader.GetDouble(start), reader.GetDouble(start + 1),
            reader.GetDouble(start + 2), reader.GetDouble(start + 3));
        return crop.IsValid ? crop : null;
    }

    private void ApplyPersonCover(long personId, long? faceId, CoverCrop? crop,
        SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand(
            "UPDATE people SET cover_face_id = $face, cover_x = $x, cover_y = $y, cover_w = $w, cover_h = $h " +
            "WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$face", (object?)faceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$x", crop is { } c ? c.X : DBNull.Value);
        cmd.Parameters.AddWithValue("$y", crop is { } c2 ? c2.Y : DBNull.Value);
        cmd.Parameters.AddWithValue("$w", crop is { } c3 ? c3.Width : DBNull.Value);
        cmd.Parameters.AddWithValue("$h", crop is { } c4 ? c4.Height : DBNull.Value);
        cmd.Parameters.AddWithValue("$id", personId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    // ---------------------------------------------------------------- Apoyo de caras

    private void InsertFaceRow(NewFace f, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("""
            INSERT INTO faces(photo_id, x, y, w, h, person_id, state, source, det_score, created_utc)
            VALUES($photo, $x, $y, $w, $h, $person, $state, $source, $score, $created);
            """, scope.Transaction);
        cmd.Parameters.AddWithValue("$photo", f.PhotoId);
        cmd.Parameters.AddWithValue("$x", f.Rect.X);
        cmd.Parameters.AddWithValue("$y", f.Rect.Y);
        cmd.Parameters.AddWithValue("$w", f.Rect.W);
        cmd.Parameters.AddWithValue("$h", f.Rect.H);
        cmd.Parameters.AddWithValue("$person", (object?)f.PersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)f.State);
        cmd.Parameters.AddWithValue("$source", (int)f.Source);
        cmd.Parameters.AddWithValue("$score", (object?)f.DetScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", NowUtc());
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void InsertFaceRow(Face f, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("""
            INSERT INTO faces(id, photo_id, x, y, w, h, person_id, state, source, det_score,
                              suggested_person_id, suggested_score, cluster_id, created_utc)
            VALUES($id, $photo, $x, $y, $w, $h, $person, $state, $source, $score, $suggested, $suggestedScore, $cluster, $created);
            """, scope.Transaction);
        cmd.Parameters.AddWithValue("$id", f.Id);
        cmd.Parameters.AddWithValue("$photo", f.PhotoId);
        cmd.Parameters.AddWithValue("$x", f.Rect.X);
        cmd.Parameters.AddWithValue("$y", f.Rect.Y);
        cmd.Parameters.AddWithValue("$w", f.Rect.W);
        cmd.Parameters.AddWithValue("$h", f.Rect.H);
        cmd.Parameters.AddWithValue("$person", (object?)f.PersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)f.State);
        cmd.Parameters.AddWithValue("$source", (int)f.Source);
        cmd.Parameters.AddWithValue("$score", (object?)f.DetScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$suggested", (object?)f.SuggestedPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$suggestedScore", (object?)f.SuggestedScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cluster", (object?)f.ClusterId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", f.CreatedUtc);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void DeleteFaceRow(long id, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("DELETE FROM faces WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void UpdateFaceRect(long faceId, NormRect r, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("UPDATE faces SET x = $x, y = $y, w = $w, h = $h WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$x", r.X);
        cmd.Parameters.AddWithValue("$y", r.Y);
        cmd.Parameters.AddWithValue("$w", r.W);
        cmd.Parameters.AddWithValue("$h", r.H);
        cmd.Parameters.AddWithValue("$id", faceId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void SetFacePersonAndState(long faceId, long? personId, FaceState state, SqliteTransaction? transaction)
    {
        using var cmd = CreateCommand("UPDATE faces SET person_id = $person, state = $state WHERE id = $id;", transaction);
        cmd.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)state);
        cmd.Parameters.AddWithValue("$id", faceId);
        cmd.ExecuteNonQuery();
    }

    private void SetFaceSuggestionAndState(long faceId, long? personId, FaceState state,
        long? suggestedPersonId, double? suggestedScore, SqliteTransaction? transaction)
    {
        using var cmd = CreateCommand(
            "UPDATE faces SET person_id = $person, state = $state, suggested_person_id = $suggested, " +
            "suggested_score = $score WHERE id = $id;", transaction);
        cmd.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", (int)state);
        cmd.Parameters.AddWithValue("$suggested", (object?)suggestedPersonId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$score", (object?)suggestedScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", faceId);
        cmd.ExecuteNonQuery();
    }

    private Dictionary<long, (long? PersonId, FaceState State, long? SuggestedPersonId, double? SuggestedScore)>
        SnapshotPersonState(IReadOnlyCollection<long> ids)
    {
        Dictionary<long, (long? PersonId, FaceState State, long? SuggestedPersonId, double? SuggestedScore)> states =
            ReadPersonStates(ids);
        foreach (long id in ids)
        {
            if (!states.ContainsKey(id))
                throw new InvalidOperationException($"No existe la cara {id}.");
        }
        return states;
    }

    private void ApplyPersonState(
        IReadOnlyDictionary<long, (long? PersonId, FaceState State, long? SuggestedPersonId, double? SuggestedScore)> values)
    {
        using var scope = BeginWrite();
        foreach ((long id, (long? personId, FaceState state, long? suggested, double? score)) in values)
            SetFaceSuggestionAndState(id, personId, state, suggested, score, scope.Transaction);
        scope.Commit();
    }
}
