using System.IO;
using Argos.Core.Collections;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Storage;

/// <summary>Migración 3 (tarea 101): columnas del encuadre del retrato en `people`.</summary>
public class PortraitCropMigrationTests
{
    [Fact]
    public void MigrationThreeAddsThePortraitCropColumnsAndKeepsExistingPeople()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Root);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(tmp.Root, "argos.db"),
            ForeignKeys = true,
        }.ToString()))
        {
            connection.Open();
            Execute(connection, Schema.CreateArgosSql);
            Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '2');");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-de-prueba');");
            Execute(connection, "INSERT INTO people(id, name) VALUES(7, 'Ana');");
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);

        List<string> columns = Columns(db, "people");
        Assert.Contains("cover_x", columns);
        Assert.Contains("cover_y", columns);
        Assert.Contains("cover_w", columns);
        Assert.Contains("cover_h", columns);
        Assert.Equal("Ana", db.Catalog.GetPerson(7)!.Name);
        Assert.Null(db.Catalog.GetPersonCoverCrop(7));

        var crop = new CoverCrop(0.1, 0.2, 0.3, 0.4);
        db.Catalog.SetPersonCover(7, null, crop);

        Assert.Equal(crop, db.Catalog.GetPersonCoverCrop(7));
    }

    [Fact]
    public void ReadOnlyVersionTwoWithoutCropColumnsListsPeopleWithTheirCoverFace()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(tmp.Root);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(tmp.Root, "argos.db"),
            ForeignKeys = true,
        }.ToString()))
        {
            connection.Open();
            Execute(connection, Schema.CreateArgosSql);
            Execute(connection, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('schema_version', '2');");
            Execute(connection, "INSERT INTO meta(key, value) VALUES('collection_id', 'coleccion-v2');");
            Execute(connection, "INSERT INTO folders(id, rel_path, name) VALUES(1, 'A', 'A');");
            Execute(connection, "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, " +
                "content_hash, width, height, added_utc) VALUES(1, 1, 'a.jpg', 'A/a.jpg', 10, 0, 'hash', 100, 80, 0);");
            Execute(connection, "INSERT INTO people(id, name, cover_face_id) VALUES(7, 'Ana', 3);");
            Execute(connection, "INSERT INTO faces(id, photo_id, x, y, w, h, person_id, state, source, det_score, " +
                "created_utc) VALUES(3, 1, 0.1, 0.1, 0.2, 0.2, 7, 1, 0, 0.9, 0);");
        }

        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: true);

        PersonSummary summary = Assert.Single(new PeopleStats(db).All());
        Assert.Equal(7, summary.PersonId);
        Assert.Equal("Ana", summary.Name);
        Assert.Equal(3, summary.CoverFaceId);
        Assert.Null(summary.CoverCrop);
        Assert.Null(db.Catalog.GetPersonCoverCrop(7));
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
}
