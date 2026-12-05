using System;
using System.Collections.Generic;
using System.IO;
using Argos.Core.Model;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Storage;

/// <summary>Migración 5 (tarea 129): datos de las notas de audio y búsqueda FTS.</summary>
public class AudioNotesMigrationTests
{
    [Fact]
    public void MigrationFiveAddsTheColumnsKeepsRecordingsPendingAndIndexesTheText()
    {
        using var tmp = new TempDir();
        long recordingId;
        long photoId;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(tmp.Root, "argos.db"),
            ForeignKeys = true,
        }.ToString()))
        {
            connection.Open();
            Execute(connection, Schema.CreateArgosSql);
            foreach ((int version, string sql) in Schema.Migrations)
            {
                if (version is >= 2 and <= 4)
                    Execute(connection, sql);
            }
            Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '4');");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-v4');");
            Execute(connection, "INSERT INTO folders(id, rel_path, name) VALUES(1, 'A', 'A');");
            Execute(connection, "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, " +
                "content_hash, width, height, added_utc) VALUES(1, 1, 'a.jpg', 'A/a.jpg', 10, 0, 'hash', 100, 80, 0);");
            Execute(connection, "INSERT INTO recordings(id, photo_id, file_name, duration_ms, created_utc) " +
                "VALUES(7, 1, 'voz.mp3', 1000, 100);");
            photoId = 1;
            recordingId = 7;
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        List<string> columns = Columns(db, "recordings");
        Assert.Contains("title", columns);
        Assert.Contains("session_id", columns);
        Assert.Contains("listened_utc", columns);
        Assert.Contains("transcript_state", columns);
        Assert.Contains("transcript_text", columns);
        Assert.Contains("transcript_model", columns);
        Assert.Contains("transcript_error", columns);

        Recording recording = Assert.Single(db.Catalog.GetRecordings(photoId));
        Assert.Equal(recordingId, recording.Id);
        Assert.Null(recording.Title);
        Assert.Null(recording.SessionId);
        Assert.Null(recording.ListenedUtc);
        Assert.Equal(TranscriptState.Pending, recording.TranscriptState);
        Assert.Null(recording.TranscriptText);

        db.Catalog.ReplaceTranscriptSegments(recordingId, new[]
        {
            new TranscriptSegment(0, 1000, "la abuela"),
            new TranscriptSegment(1000, 2000, "la Abuela"),
            new TranscriptSegment(2000, 3000, "abuéla"),
        });

        Assert.Equal(3, CountMatches(db, "abuela"));
        Assert.Equal(3, CountMatches(db, "ABUELA"));

        db.Catalog.DeletePhoto(photoId);
        Assert.Equal(0, CountMatches(db, "abuela"));
        Assert.Empty(db.Catalog.GetTranscriptSegments(recordingId));
    }

    [Fact]
    public void ReadOnlyVersionFourReadsItsRecordingsWithoutTheNewColumns()
    {
        using var tmp = new TempDir();
        long recordingId;
        long photoId;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(tmp.Root, "argos.db"),
            ForeignKeys = true,
        }.ToString()))
        {
            connection.Open();
            Execute(connection, Schema.CreateArgosSql);
            foreach ((int version, string sql) in Schema.Migrations)
            {
                if (version is >= 2 and <= 4)
                    Execute(connection, sql);
            }
            Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '4');");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-v4');");
            Execute(connection, "INSERT INTO folders(id, rel_path, name) VALUES(1, 'A', 'A');");
            Execute(connection, "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, " +
                "content_hash, width, height, added_utc) VALUES(1, 1, 'a.jpg', 'A/a.jpg', 10, 0, 'hash', 100, 80, 0);");
            Execute(connection, "INSERT INTO recordings(id, photo_id, file_name, duration_ms, created_utc) " +
                "VALUES(7, 1, 'voz.mp3', 1000, 100);");
            photoId = 1;
            recordingId = 7;
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: true);

        Recording recording = Assert.Single(db.Catalog.GetRecordings(photoId));
        Assert.Equal(recordingId, recording.Id);
        Assert.Equal("voz.mp3", recording.FileName);
        Assert.Null(recording.Title);
        Assert.Null(recording.SessionId);
        Assert.Null(recording.ListenedUtc);
        Assert.Equal(TranscriptState.Pending, recording.TranscriptState);
        Assert.Null(recording.TranscriptText);
        Assert.Null(recording.TranscriptModel);
        Assert.Null(recording.TranscriptError);
        Assert.Empty(db.Catalog.GetTranscriptSegments(recordingId));

        var row = Assert.Single(db.Catalog.GetRecordingRows());
        Assert.Equal("A/a.jpg", row.PhotoRelPath);
        Assert.Equal("A", row.FolderRelPath);
    }

    [Fact]
    public void AFreshDatabaseHasTheAudioNoteTables()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        Assert.True(TableExists(db, "transcript_segments"));
        Assert.True(TableExists(db, "transcript_fts"));
        Assert.Equal(6, ReadSchemaVersion(db));
    }

    private static int CountMatches(CatalogDb db, string text)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM transcript_fts WHERE transcript_fts MATCH $text;";
        cmd.Parameters.AddWithValue("$text", text);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static bool TableExists(CatalogDb db, string table)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name = $name;";
        cmd.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static int ReadSchemaVersion(CatalogDb db)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
        return int.Parse((string)cmd.ExecuteScalar()!);
    }

    private static List<string> Columns(CatalogDb db, string table)
    {
        var columns = new List<string>();
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        return columns;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
