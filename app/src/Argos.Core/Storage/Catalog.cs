using System.Globalization;
using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>Lecturas y escrituras sobre la base de una colección.</summary>
public sealed partial class Catalog
{
    private const int BatchSize = 500;

    private const string PhotoColumns =
        "id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height, orientation, user_rotation, " +
        "taken, rating, pick, color, place_id, note, phash, missing, added_utc";
    private const string FolderColumns = "id, rel_path, parent_id, name, cover_photo_id, place_id, note";
    private const string FaceColumns =
        "id, photo_id, x, y, w, h, person_id, state, source, det_score, suggested_person_id, suggested_score, cluster_id, created_utc";
    private const string PersonColumns = "id, name, birth_year, death_year, relation, note, cover_face_id";
    private const string PlaceColumns = "id, parent_id, name";
    private const string LegacyRecordingColumns =
        "id, photo_id, file_name, duration_ms, created_utc";
    private const string LegacyRecordingColumnsAliased =
        "r.id, r.photo_id, r.file_name, r.duration_ms, r.created_utc";
    private const string RecordingColumnsV5 =
        "id, photo_id, file_name, duration_ms, created_utc, title, session_id, listened_utc, transcript_state, " +
        "transcript_text, transcript_model, transcript_error";
    private const string RecordingColumnsV5Aliased =
        "r.id, r.photo_id, r.file_name, r.duration_ms, r.created_utc, r.title, r.session_id, r.listened_utc, " +
        "r.transcript_state, r.transcript_text, r.transcript_model, r.transcript_error";

    /// <summary>Columnas de `recordings` según lo que tenga la base abierta (una v4 en solo lectura no migra).</summary>
    private string RecordingColumns => _hasAudioNotes ? RecordingColumnsV5 : LegacyRecordingColumns;

    private string RecordingColumnsAliased => _hasAudioNotes ? RecordingColumnsV5Aliased : LegacyRecordingColumnsAliased;

    private readonly SqliteConnection _connection;
    private readonly UndoStack _undo;
    private readonly bool _readOnly;
    private readonly bool _hasMetadataV2;
    private readonly bool _hasPortraitCrop;
    private readonly bool _hasAudioNotes;
    private readonly string _readOnlyReason = "la colección se abrió en solo lectura";
    private SqliteTransaction? _ambientTransaction;

    internal Catalog(SqliteConnection connection, UndoStack undo, bool readOnly, bool hasMetadataV2,
        bool hasPortraitCrop, bool hasAudioNotes)
    {
        _connection = connection;
        _undo = undo;
        _readOnly = readOnly;
        _hasMetadataV2 = hasMetadataV2;
        _hasPortraitCrop = hasPortraitCrop;
        _hasAudioNotes = hasAudioNotes;
        _undo.TransactionRunner = RunInTransaction;
    }

    /// <summary>
    /// La base tiene las columnas del encuadre del retrato (`cover_x..cover_h`, esquema 3). Una
    /// base anterior abierta en solo lectura no se migra: se lee solo `cover_face_id`.
    /// </summary>
    internal bool HasPortraitCrop => _hasPortraitCrop;

    /// <summary>Conexión de escritura, expuesta para consultas a medida de solo lectura.</summary>
    public SqliteConnection Connection => _connection;

    private void EnsureWritable()
    {
        if (_readOnly)
            throw new ReadOnlyCatalogException(_readOnlyReason);
    }

    private static long NowUtc() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static long[] Distinct(IReadOnlyCollection<long> ids) => ids.Distinct().ToArray();

    private static string CountLabel(int count, string singular, string plural) =>
        count == 1 ? $"1 {singular}" : $"{count} {plural}";

    private SqliteCommand CreateCommand(string sql, SqliteTransaction? transaction = null)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = transaction;
        return cmd;
    }

    /// <summary>Ejecuta una acción de deshacer/rehacer en una sola transacción.</summary>
    internal void RunInTransaction(Action action)
    {
        if (_ambientTransaction is not null)
        {
            action();
            return;
        }

        using var transaction = _connection.BeginTransaction();
        _ambientTransaction = transaction;
        try
        {
            action();
            transaction.Commit();
        }
        finally
        {
            _ambientTransaction = null;
        }
    }

    /// <summary>Alcance de escritura: propio (se confirma al final) o prestado (lo confirma quien lo abrió).</summary>
    private WriteScope BeginWrite(SqliteTransaction? explicitTransaction = null)
    {
        if (explicitTransaction is not null)
            return new WriteScope(explicitTransaction, owned: false);
        if (_ambientTransaction is not null)
            return new WriteScope(_ambientTransaction, owned: false);
        return new WriteScope(_connection.BeginTransaction(), owned: true);
    }

    private readonly struct WriteScope : IDisposable
    {
        private readonly bool _owned;

        public WriteScope(SqliteTransaction transaction, bool owned)
        {
            Transaction = transaction;
            _owned = owned;
        }

        public SqliteTransaction Transaction { get; }

        public void Commit()
        {
            if (_owned)
                Transaction.Commit();
        }

        public void Dispose()
        {
            if (_owned)
                Transaction.Dispose();
        }
    }

    private static IEnumerable<long[]> Chunks(IEnumerable<long> ids)
    {
        var buffer = new List<long>(BatchSize);
        foreach (long id in ids)
        {
            buffer.Add(id);
            if (buffer.Count == BatchSize)
            {
                yield return buffer.ToArray();
                buffer.Clear();
            }
        }
        if (buffer.Count > 0)
            yield return buffer.ToArray();
    }

    private static string BindLongs(SqliteCommand cmd, IReadOnlyList<long> values, string prefix)
    {
        var names = new List<string>(values.Count);
        for (int index = 0; index < values.Count; index++)
        {
            string name = prefix + index.ToString(CultureInfo.InvariantCulture);
            names.Add(name);
            cmd.Parameters.AddWithValue(name, values[index]);
        }
        return string.Join(", ", names);
    }

    // ---------------------------------------------------------------- Columnas sueltas

    private object? ReadColumn(string table, string keyColumn, long key, string column, SqliteTransaction? transaction = null)
    {
        using var cmd = CreateCommand($"SELECT {column} FROM {table} WHERE {keyColumn} = $key;", transaction);
        cmd.Parameters.AddWithValue("$key", key);
        object? result = cmd.ExecuteScalar();
        return result is DBNull ? null : result;
    }

    private void ApplyColumn(string table, string keyColumn, long key, string column, object? value, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand($"UPDATE {table} SET {column} = $value WHERE {keyColumn} = $key;", scope.Transaction);
        cmd.Parameters.AddWithValue("$value", value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void ApplyColumns(string table, string keyColumn, IReadOnlyDictionary<long, object?> values, string column)
    {
        using var scope = BeginWrite();
        foreach ((long key, object? value) in values)
            ApplyColumn(table, keyColumn, key, column, value, scope.Transaction);
        scope.Commit();
    }

    // ---------------------------------------------------------------- Lecturas por lotes

    private Dictionary<long, object?> ReadPhotoColumns(IReadOnlyCollection<long> ids, string column, SqliteTransaction? transaction)
    {
        var values = new Dictionary<long, object?>(ids.Count);
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty, transaction);
            cmd.CommandText = $"SELECT id, {column} FROM photos WHERE id IN ({BindLongs(cmd, chunk, "$id")});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                values[reader.GetInt64(0)] = reader.IsDBNull(1) ? null : reader.GetValue(1);
        }
        return values;
    }

    private Dictionary<long, Face> ReadFacesByIds(IReadOnlyCollection<long> ids)
    {
        var faces = new Dictionary<long, Face>(ids.Count);
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = $"SELECT {FaceColumns} FROM faces WHERE id IN ({BindLongs(cmd, chunk, "$id")});";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Face face = ReadFace(reader);
                faces[face.Id] = face;
            }
        }
        return faces;
    }

    private Dictionary<long, (long? PersonId, FaceState State, long? SuggestedPersonId, double? SuggestedScore)>
        ReadPersonStates(IReadOnlyCollection<long> ids)
    {
        var states = new Dictionary<long, (long? PersonId, FaceState State, long? SuggestedPersonId, double? SuggestedScore)>(ids.Count);
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = CreateCommand(string.Empty);
            cmd.CommandText = "SELECT id, person_id, state, suggested_person_id, suggested_score FROM faces WHERE id IN (" +
                BindLongs(cmd, chunk, "$id") + ");";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                states[reader.GetInt64(0)] = (
                    reader.IsDBNull(1) ? null : reader.GetInt64(1),
                    (FaceState)reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4));
            }
        }
        return states;
    }

    // ---------------------------------------------------------------- Lectores de fila

    private static Folder ReadFolder(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3),
        r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(6) ? null : r.GetString(6));

    private static Photo ReadPhoto(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6),
        r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.IsDBNull(11) ? null : r.GetString(11),
        r.GetInt32(12), (Pick)r.GetInt32(13), (ColorLabel)r.GetInt32(14),
        r.IsDBNull(15) ? null : r.GetInt64(15), r.IsDBNull(16) ? null : r.GetString(16),
        r.IsDBNull(17) ? null : r.GetInt64(17), r.GetInt64(18) != 0, r.GetInt64(19));

    private static Person ReadPerson(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3),
        r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6));

    private static Face ReadFace(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetInt64(1),
        new NormRect(r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5)),
        r.IsDBNull(6) ? null : r.GetInt64(6), (FaceState)r.GetInt32(7), (FaceSource)r.GetInt32(8),
        r.IsDBNull(9) ? null : r.GetDouble(9), r.IsDBNull(10) ? null : r.GetInt64(10),
        r.IsDBNull(11) ? null : r.GetDouble(11), r.IsDBNull(12) ? null : r.GetInt64(12), r.GetInt64(13));

    private static Place ReadPlace(SqliteDataReader r) => new(
        r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2));

    private Recording ReadRecording(SqliteDataReader r)
    {
        if (!_hasAudioNotes)
        {
            return new Recording(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4));
        }

        return new Recording(
            r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3), r.GetInt64(4),
            r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt64(6),
            r.IsDBNull(7) ? null : r.GetInt64(7),
            (TranscriptState)r.GetInt32(8),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.IsDBNull(11) ? null : r.GetString(11));
    }
}
