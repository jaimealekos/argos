using System;
using System.Collections.Generic;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Printing;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Printing;

/// <summary>Registro de impresión: migración, alta, lectura, solo lectura y fichero pendiente.</summary>
public class PrintLogRepositoryTests
{
    [Fact]
    public void MigrationCreatesThePrintLogTable()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);

        using SqliteCommand cmd = session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'print_log';";
        Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));

        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'idx_print_log_when';";
        Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void AppendAndListKeepNewestFirstAndReadNullFields()
    {
        using var tmp = new TempDir();
        string pending = PendingPath(tmp);
        using var session = CollectionSession.Open(tmp.Root);

        var older = Entry(new DateTime(2026, 11, 18, 10, 0, 0), photoId: 1, "A/a.jpg");
        var newer = Entry(new DateTime(2026, 11, 19, 10, 0, 0), photoId: null, null) with
        {
            PaperSize = null,
            PaperType = null,
            Quality = null,
            Profile = null,
        };

        Assert.True(PrintLogRepository.Append(session, older, pending));
        Assert.True(PrintLogRepository.Append(session, newer, pending));

        IReadOnlyList<PrintLogEntry> rows = PrintLogRepository.List(session);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new DateTime(2026, 11, 19, 10, 0, 0), rows[0].When);
        Assert.Null(rows[0].PhotoId);
        Assert.Null(rows[0].PhotoRelPath);
        Assert.Null(rows[0].PaperSize);
        Assert.Null(rows[0].Quality);
        Assert.Null(rows[0].Profile);
        Assert.Equal("A/a.jpg", rows[1].PhotoRelPath);
    }

    [Fact]
    public void ReadOnlyCollectionWritesThroughATemporarySession()
    {
        using var tmp = new TempDir();
        string pending = PendingPath(tmp);
        using (var writable = CollectionSession.Open(tmp.Root))
        {
            // La colección ya existe y está cerrada en solo lectura; no se usa esta sesión.
        }

        using var readOnly = CollectionSession.Open(tmp.Root,
            new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "prueba"));

        Assert.True(SetEntry(readOnly, Entry(DateTime.Now, 7, "A/a.jpg"), pending));
        Assert.Single(PrintLogRepository.List(readOnly));
    }

    [Fact]
    public void LockedCollectionLeavesAPendingRowThatIsFlushedWithoutDuplicates()
    {
        using var tmp = new TempDir();
        string pending = PendingPath(tmp);
        using var writer = CollectionSession.Open(tmp.Root);
        using var reader = CollectionSession.Open(tmp.Root,
            new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "prueba"));

        var entry = Entry(new DateTime(2026, 11, 19, 12, 0, 0), 3, "A/a.jpg");
        Assert.False(PrintLogRepository.Append(reader, entry, pending));
        Assert.Single(PrintLogRepository.ListPending(pending));

        writer.Dispose();
        Assert.True(PrintLogRepository.Append(reader, Entry(new DateTime(2026, 11, 19, 13, 0, 0), 4, "B/b.jpg"),
            pending));
        Assert.Empty(PrintLogRepository.ListPending(pending));

        IReadOnlyList<PrintLogEntry> rows = PrintLogRepository.List(reader);
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, row => row.PhotoId == 3);
        Assert.Single(rows, row => row.PhotoId == 4);
    }

    [Fact]
    public void ListAllSumsTwoCollectionsAndReportsTheUnavailableOne()
    {
        string pending = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "argos-printlog-pending-" + Guid.NewGuid().ToString("N") + ".json");
        using var first = new TempDir();
        using var second = new TempDir();
        string missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "argos-printlog-missing-" + Guid.NewGuid().ToString("N"));

        try
        {
            using (var session = CollectionSession.Open(first.Root))
            {
                PrintLogRepository.Append(session, Entry(DateTime.Now.AddMinutes(-2), 1, "A/a.jpg"), pending);
                PrintLogRepository.Append(session, Entry(DateTime.Now.AddMinutes(-1), 2, "A/b.jpg"), pending);
            }

            using (var session = CollectionSession.Open(second.Root))
                PrintLogRepository.Append(session, Entry(DateTime.Now, 3, "B/c.jpg"), pending);

            PrintLogAllResult result = PrintLogRepository.ListAll(
                [(first.Root, "Primera"), (second.Root, "Segunda"), (missing, "Tercera")], pending);

            Assert.Equal(3, result.Rows.Count);
            Assert.Equal(new[] { "Tercera" }, result.UnavailableCollections);
            Assert.Equal("Segunda", result.Rows[0].CollectionName);
            Assert.Equal(new[] { "Primera", "Primera", "Segunda" },
                result.Rows.Select(row => row.CollectionName).OrderBy(name => name, StringComparer.Ordinal));
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
        }
    }

    [Fact]
    public void ListAllIncludesThePendingRowsOfTheirCollection()
    {
        string pending = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "argos-printlog-pending-" + Guid.NewGuid().ToString("N") + ".json");
        using var first = new TempDir();
        using var second = new TempDir();

        try
        {
            using (var writer = CollectionSession.Open(first.Root))
            {
                using var reader = CollectionSession.Open(first.Root,
                    new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "prueba"));
                Assert.False(PrintLogRepository.Append(reader,
                    Entry(new DateTime(2026, 11, 19, 9, 0, 0), 9, "A/a.jpg"), pending));
            }

            using (var session = CollectionSession.Open(second.Root))
                Assert.True(PrintLogRepository.Append(session,
                    Entry(new DateTime(2026, 11, 19, 8, 0, 0), 10, "B/b.jpg"), pending));

            PrintLogAllResult result = PrintLogRepository.ListAll(
                [(first.Root, "Primera"), (second.Root, "Segunda")], pending);

            Assert.Equal(2, result.Rows.Count);
            Assert.Empty(result.UnavailableCollections);
            PrintLogRow pendingRow = Assert.Single(result.Rows, row => row.Entry.PhotoId == 9);
            Assert.Equal("Primera", pendingRow.CollectionName);
            Assert.Equal("A/a.jpg", pendingRow.Entry.PhotoRelPath);
            Assert.Equal(9, result.Rows[0].Entry.PhotoId);
        }
        finally
        {
            DeletePending(pending);
        }
    }

    [Fact]
    public void CorruptPendingFileIsMovedAsideBeforeSavingNewRows()
    {
        using var tmp = new TempDir();
        string pending = PendingPath(tmp);
        const string corrupt = "{ esto no es json";
        File.WriteAllText(pending, corrupt);

        Assert.Empty(PrintLogRepository.ListPending(pending));

        string directory = System.IO.Path.GetDirectoryName(pending)!;
        string[] moved = Directory.GetFiles(directory, System.IO.Path.GetFileName(pending) + ".corrupt-*");
        string copy = Assert.Single(moved);
        Assert.Equal(corrupt, File.ReadAllText(copy));

        using var writer = CollectionSession.Open(tmp.Root);
        using var reader = CollectionSession.Open(tmp.Root,
            new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "prueba"));
        Assert.False(PrintLogRepository.Append(reader,
            Entry(new DateTime(2026, 11, 19, 12, 0, 0), 3, "A/a.jpg"), pending));

        (string CollectionRoot, PrintLogEntry Entry) row =
            Assert.Single(PrintLogRepository.ListPending(pending));
        Assert.Equal(3, row.Entry.PhotoId);
        Assert.Single(Directory.GetFiles(directory, System.IO.Path.GetFileName(pending) + ".corrupt-*"));
    }

    private static void DeletePending(string pending)
    {
        if (File.Exists(pending))
            File.Delete(pending);
        foreach (string copy in Directory.GetFiles(System.IO.Path.GetDirectoryName(pending)!,
                     System.IO.Path.GetFileName(pending) + ".corrupt-*"))
            File.Delete(copy);
    }

    private static bool SetEntry(CollectionSession session, PrintLogEntry entry, string pending)
        => PrintLogRepository.Append(session, entry, pending);

    private static string PendingPath(TempDir tmp)
        => System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "argos-printlog-pending-" + Guid.NewGuid().ToString("N") + ".json");

    private static PrintLogEntry Entry(DateTime when, long? photoId, string? relPath) => new(
        when, photoId, relPath, "15 × 10 cm", 15, 10,
        "Papel brillante", "Fotográfico", "Alta", 300, 1772, 1181, 1.2, 2, true,
        "Impresora de prueba", "Perfil.icc");
}
