using System;
using System.Collections.Generic;
using System.IO;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class MetadataMigrationTests
{
    [Fact]
    public void MigrationTwoAddsGpsColumnsAndTriggersToVersionOneDatabase()
    {
        using var tmp = new TempDir();
        long first;
        long second;
        using (SqliteConnection connection = CreateVersionOne(tmp.Root, out first, out second))
        {
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        using (var version = db.Catalog.Connection.CreateCommand())
        {
            version.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
            Assert.Equal("6", version.ExecuteScalar());
        }

        Assert.Contains("lat", Columns(db, "photos"));
        Assert.Contains("lon", Columns(db, "photos"));
        Assert.Contains("gps_state", Columns(db, "photos"));
        Assert.Contains("rev", Columns(db, "metadata_dirty"));
        Assert.Equal(5, Count(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'trg_meta_%';"));
        Assert.Equal(0L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));

        Assert.Equal(0, GpsState(db, first));
        Assert.Equal(0, GpsState(db, second));

        db.Catalog.SetRating(new[] { first }, 4);
        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));
        Assert.Equal(1L, Rev(db, first));

        using (var cmd = db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE metadata_dirty SET attempts = 5;";
            cmd.ExecuteNonQuery();
        }
        db.Catalog.SetRating(new[] { first }, 5);
        Assert.Equal(2L, Rev(db, first));
        Assert.Equal(0L, Count(db, "SELECT attempts FROM metadata_dirty WHERE photo_id = " + first + ";"));

        using (db.SuspendMetadataTracking())
            db.Catalog.SetColor(new[] { second }, ColorLabel.Blue);
        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));

        db.Catalog.SetColor(new[] { second }, ColorLabel.Blue);
        Assert.Equal(2L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));
    }

    [Fact]
    public void MigrationSixRecreatesTheTriggerForPlaceChangesOnAVersionFiveDatabase()
    {
        using var tmp = new TempDir();
        long photo;
        using (SqliteConnection connection = CreateVersionFive(tmp.Root, out photo))
        {
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        using (var version = db.Catalog.Connection.CreateCommand())
        {
            version.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
            Assert.Equal("6", version.ExecuteScalar());
        }

        long place = db.Catalog.EnsurePlace(new[] { "España", "Madrid" });
        db.Catalog.SetPhotoPlace(new[] { photo }, place);

        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));
        Assert.Equal(1L, Rev(db, photo));
        Assert.Equal(0L, Count(db, "SELECT attempts FROM metadata_dirty WHERE photo_id = " + photo + ";"));
    }

    [Fact]
    public void ReadOnlyVersionOneDatabaseReturnsEmptyMetadataAndGeoQueries()
    {
        using var tmp = new TempDir();
        using (SqliteConnection connection = CreateVersionOne(tmp.Root, out _, out _))
        {
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: true);

        Assert.Empty(db.Catalog.GetGeoPoints(null));
        Assert.Empty(db.Catalog.GetPhotosWithoutGps());
        Assert.Equal(0, db.Catalog.GetMetadataDirtyCount());
        Assert.Empty(db.Catalog.GetMetadataDirtyBatch(10));
    }

    [Fact]
    public void UserEditsOfPeopleAndFacesMarkThePhotoAndAnalysisFacesDoNot()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        long folder = db.Catalog.EnsureFolder("A");
        long photo = db.Catalog.InsertPhoto(new NewPhoto(folder, "a.jpg", "A/a.jpg", 10, 0, "hash", 100, 80, 1, null));
        long person = db.Catalog.CreatePerson("Ana");

        long analysisFace = db.Catalog.InsertFace(new NewFace(photo, new NormRect(0.1, 0.1, 0.2, 0.2), null,
            FaceState.Unconfirmed, FaceSource.Detector, 0.9));
        Assert.Equal(0L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));

        long confirmed = db.Catalog.InsertFace(new NewFace(photo, new NormRect(0.2, 0.2, 0.2, 0.2), person,
            FaceState.Confirmed, FaceSource.Manual, null));
        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));

        DeleteDirty(db);
        db.Catalog.RenamePerson(person, "Ana María");
        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));

        DeleteDirty(db);
        db.Catalog.DeleteFaces(new[] { confirmed, analysisFace });
        Assert.Equal(1L, Count(db, "SELECT COUNT(*) FROM metadata_dirty;"));
    }

    private static SqliteConnection CreateVersionOne(string root, out long first, out long second)
    {
        Directory.CreateDirectory(root);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "argos.db"),
            ForeignKeys = true,
        }.ToString());
        connection.Open();

        Execute(connection, Schema.CreateArgosSql);
        Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
        Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '1');");
        Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-de-prueba');");
        Execute(connection, "INSERT INTO folders(id, rel_path, name) VALUES(1, 'A', 'A');");
        Execute(connection, """
            INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height,
                               added_utc)
            VALUES(1, 1, 'a.jpg', 'A/a.jpg', 10, 0, 'hash-a', 100, 80, 0);
            """);
        Execute(connection, """
            INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height,
                               added_utc)
            VALUES(2, 1, 'b.jpg', 'A/b.jpg', 10, 0, 'hash-b', 100, 80, 0);
            """);
        first = 1;
        second = 2;
        return connection;
    }

    private static SqliteConnection CreateVersionFive(string root, out long photo)
    {
        Directory.CreateDirectory(root);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "argos.db"),
            ForeignKeys = true,
        }.ToString());
        connection.Open();

        Execute(connection, Schema.CreateArgosSql);
        foreach ((int version, string sql) in Schema.Migrations)
        {
            if (version is >= 2 and <= 5)
                Execute(connection, sql);
        }
        Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
        Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '5');");
        Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-v5');");
        Execute(connection, "INSERT INTO folders(id, rel_path, name) VALUES(1, 'A', 'A');");
        Execute(connection, """
            INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height,
                               added_utc)
            VALUES(1, 1, 'a.jpg', 'A/a.jpg', 10, 0, 'hash-a', 100, 80, 0);
            """);
        photo = 1;
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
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

    private static long Count(CatalogDb db, string sql)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static long Rev(CatalogDb db, long photoId)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT rev FROM metadata_dirty WHERE photo_id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static int GpsState(CatalogDb db, long photoId)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT gps_state FROM photos WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static void DeleteDirty(CatalogDb db)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM metadata_dirty;";
        cmd.ExecuteNonQuery();
    }
}
