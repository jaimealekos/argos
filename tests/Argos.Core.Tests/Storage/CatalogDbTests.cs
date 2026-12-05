using System;
using System.IO;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Storage;

public class CatalogDbTests
{
    [Fact]
    public void OpenEmptyDirectoryCreatesSchemaAndReopenDoesNotDuplicate()
    {
        using var tmp = new TempDir();
        string collectionId;
        int tableCount;

        using (var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            collectionId = db.CollectionId;
            Assert.False(string.IsNullOrWhiteSpace(collectionId));
            Assert.Equal("ok", db.QuickCheck());
            Assert.Equal("6", ReadMeta(db.Catalog.Connection, "schema_version"));
            tableCount = CountTables(db.Catalog.Connection);
        }

        using (var reopened = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            Assert.Equal(collectionId, reopened.CollectionId);
            Assert.Equal("6", ReadMeta(reopened.Catalog.Connection, "schema_version"));
            Assert.Equal(tableCount, CountTables(reopened.Catalog.Connection));
        }
    }

    [Theory]
    [InlineData(JournalMode.Wal, "wal")]
    [InlineData(JournalMode.Delete, "delete")]
    public void JournalModeMatchesRequested(JournalMode mode, string expected)
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, mode, readOnly: false);

        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.Equal(expected, ((string)cmd.ExecuteScalar()!).ToLowerInvariant());
    }

    [Fact]
    public void ReadOnlyDatabaseRejectsWrites()
    {
        using var tmp = new TempDir();
        long photoId;

        using (var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            long folderId = db.Catalog.EnsureFolder("A");
            photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        }

        using var readOnly = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: true);
        Assert.Throws<ReadOnlyCatalogException>(() => readOnly.Catalog.SetRating(new[] { photoId }, 3));
    }

    [Fact]
    public void BackupToProducesCopyWithSameRows()
    {
        using var tmp = new TempDir();
        string backupDir = Path.Combine(tmp.Root, "backup");
        string backupFile = Path.Combine(backupDir, "argos.db");

        using (var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            long folderId = db.Catalog.EnsureFolder("A");
            long photoId = db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
            db.BackupTo(backupFile);
            Assert.Single(db.Catalog.GetPhotos());
            Assert.NotNull(db.Catalog.GetPhoto(photoId));
        }

        using var copy = CatalogDb.Open(backupDir, JournalMode.Delete, readOnly: false);
        Assert.Single(copy.Catalog.GetPhotos());
    }

    [Fact]
    public void BackupToWorksOnReadOnlyDatabase()
    {
        using var tmp = new TempDir();
        string backupDir = Path.Combine(tmp.Root, "backup-ro");
        string backupFile = Path.Combine(backupDir, "argos.db");

        using (var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            long folderId = db.Catalog.EnsureFolder("A");
            db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
        }

        using (var readOnly = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: true))
        {
            readOnly.BackupTo(backupFile);
        }

        using var copy = CatalogDb.Open(backupDir, JournalMode.Delete, readOnly: false);
        Assert.Single(copy.Catalog.GetPhotos());
    }

    [Fact]
    public void SchemaTooNewThrows()
    {
        using var tmp = new TempDir();

        using (var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false))
        {
            using var cmd = db.Catalog.Connection.CreateCommand();
            cmd.CommandText = "UPDATE meta SET value = '99' WHERE key = 'schema_version';";
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<SchemaTooNewException>(() => CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false));
    }

    private static string? ReadMeta(SqliteConnection connection, string key)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    private static int CountTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
