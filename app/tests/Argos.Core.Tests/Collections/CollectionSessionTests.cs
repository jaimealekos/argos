using System;
using System.IO;
using System.Linq;
using System.Text;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class CollectionSessionTests
{
    [Fact]
    public void OpenEmptyCollectionCreatesFilesAndDisposeReleasesLock()
    {
        using var tmp = new TempDir();

        using (var session = CollectionSession.Open(tmp.Root))
        {
            Assert.False(session.ReadOnly);
            Assert.Null(session.ReadOnlyReason);
            Assert.Equal(Path.Combine(tmp.Root, "_argos"), session.ArgosDir);
            Assert.True(session.Integrity.Ok);

            foreach (string file in new[] { "argos.db", "vectors.db", "thumbs.db", "faces.db", "argos.lock" })
                Assert.True(File.Exists(Path.Combine(session.ArgosDir, file)), $"falta {file}");
        }

        Assert.False(File.Exists(CollectionsTestSupport.LockPath(tmp.Root)));
    }

    [Fact]
    public void LocalCollectionUsesWalJournal()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);

        using var cmd = session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", ((string)cmd.ExecuteScalar()!).ToLowerInvariant());
    }

    [Fact]
    public void SecondOpenWhileFirstAliveIsReadOnlyAndNamesMachine()
    {
        using var tmp = new TempDir();
        using var first = CollectionSession.Open(tmp.Root);
        Assert.False(first.ReadOnly);

        using var second = CollectionSession.Open(tmp.Root);

        Assert.True(second.ReadOnly);
        Assert.NotNull(second.ReadOnlyReason);
        Assert.Contains(Environment.MachineName, second.ReadOnlyReason!);
    }

    [Fact]
    public void ReadOnlySessionOpensCachesWithoutDdl()
    {
        using var tmp = new TempDir();
        using var first = CollectionSession.Open(tmp.Root);

        string vectors = Path.Combine(first.ArgosDir, "vectors.db");
        string thumbs = Path.Combine(first.ArgosDir, "thumbs.db");
        string faces = Path.Combine(first.ArgosDir, "faces.db");
        long vectorsLength = new FileInfo(vectors).Length;
        long thumbsLength = new FileInfo(thumbs).Length;
        long facesLength = new FileInfo(faces).Length;

        using var second = CollectionSession.Open(tmp.Root);

        Assert.True(second.ReadOnly);
        Assert.Empty(second.Vectors.GetFaceVectors("modelo"));
        Assert.Null(second.Thumbs.Get(1));
        Assert.Null(second.FaceCrops.Get(1));

        Assert.Equal(vectorsLength, new FileInfo(vectors).Length);
        Assert.Equal(thumbsLength, new FileInfo(thumbs).Length);
        Assert.Equal(facesLength, new FileInfo(faces).Length);
    }

    [Fact]
    public void StaleLockFromOtherMachineIsTaken()
    {
        using var tmp = new TempDir();
        DateTime now = DateTime.UtcNow;
        CollectionsTestSupport.WriteLockFile(tmp.Root,
            new LockInfo("OTRO-EQUIPO", 4242, now.AddMinutes(-30), now.AddMinutes(-20)));

        using var session = CollectionSession.Open(tmp.Root);

        Assert.False(session.ReadOnly);
    }

    [Fact]
    public void LockFromSameMachineWithDeadProcessIsTaken()
    {
        using var tmp = new TempDir();
        DateTime now = DateTime.UtcNow;
        CollectionsTestSupport.WriteLockFile(tmp.Root,
            new LockInfo(Environment.MachineName, int.MaxValue - 1, now.AddMinutes(-1), now));

        using var session = CollectionSession.Open(tmp.Root);

        Assert.False(session.ReadOnly);
    }

    [Fact]
    public void ForceReadOnlyWithoutDataThrowsActionableMessageWithoutCreatingArgos()
    {
        using var tmp = new TempDir();

        var ex = Assert.Throws<InvalidOperationException>(
            () => CollectionSession.Open(tmp.Root, new CollectionOpenOptions(ForceReadOnly: true)));

        Assert.Contains("solo lectura", ex.Message);
        Assert.Contains("argos.db", ex.Message);
        Assert.False(Directory.Exists(CollectionsTestSupport.ArgosDir(tmp.Root)));
    }

    [Fact]
    public void ForceReadOnlyDoesNotTakeTheLockOrWriteAnything()
    {
        using var tmp = new TempDir();
        using (var writable = CollectionSession.Open(tmp.Root))
        {
            long folder = writable.Db.Catalog.EnsureFolder("A");
            writable.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/one.jpg"));
        }

        // Las conexiones de las cachés pueden seguir en el pool de SQLite y retener los ficheros.
        SqliteConnection.ClearAllPools();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);
        string[] files = { "argos.db", "vectors.db", "thumbs.db", "faces.db" };
        var before = files.ToDictionary(file => file, file => File.ReadAllBytes(Path.Combine(argosDir, file)));
        int backupsBefore = CollectionProbe.ListBackups(tmp.Root).Count;

        using (var readOnly = CollectionSession.Open(tmp.Root,
            new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "ajuste de este ordenador")))
        {
            Assert.True(readOnly.ReadOnly);
            Assert.Equal("ajuste de este ordenador", readOnly.ReadOnlyReason);
            Assert.False(File.Exists(CollectionsTestSupport.LockPath(tmp.Root)));

            // Una escritura de edición falla en la sesión de solo lectura y no toca los ficheros.
            Assert.Throws<Argos.Core.Storage.ReadOnlyCatalogException>(
                () => readOnly.Db.Catalog.SetRating(new[] { 1L }, 5));
        }

        SqliteConnection.ClearAllPools();
        foreach (string file in files)
            Assert.Equal(before[file], File.ReadAllBytes(Path.Combine(argosDir, file)));
        Assert.Equal(backupsBefore, CollectionProbe.ListBackups(tmp.Root).Count);
        Assert.False(File.Exists(CollectionsTestSupport.LockPath(tmp.Root)));
    }

    [Fact]
    public void ForceReadOnlyWithMissingCachesDoesNotCreateThem()
    {
        using var tmp = new TempDir();
        using (var writable = CollectionSession.Open(tmp.Root))
        {
            long folder = writable.Db.Catalog.EnsureFolder("A");
            writable.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/one.jpg"));
        }

        SqliteConnection.ClearAllPools();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);
        string[] caches = { "vectors.db", "thumbs.db", "faces.db" };
        foreach (string cache in caches)
            File.Delete(Path.Combine(argosDir, cache));

        using (var readOnly = CollectionSession.Open(tmp.Root, new CollectionOpenOptions(ForceReadOnly: true)))
        {
            Assert.True(readOnly.ReadOnly);
            Assert.Empty(readOnly.Vectors.GetFaceVectors("modelo"));
            Assert.Null(readOnly.Thumbs.Get(1));
            Assert.Null(readOnly.FaceCrops.Get(1));
            Assert.False(Directory.Exists(readOnly.AudioDir));
        }

        foreach (string cache in caches)
            Assert.False(File.Exists(Path.Combine(argosDir, cache)), $"se creó {cache} en solo lectura");
    }

    [Fact]
    public void WholeGarbageDatabaseOpensReadOnlyWithoutException()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);
        Directory.CreateDirectory(argosDir);
        File.WriteAllBytes(Path.Combine(argosDir, "argos.db"), Encoding.UTF8.GetBytes(new string('x', 8192)));

        CollectionSession? session = null;
        Exception? failure = Record.Exception(() => session = CollectionSession.Open(tmp.Root));

        Assert.Null(failure);
        Assert.NotNull(session);
        using (session!)
        {
            Assert.True(session!.ReadOnly);
            Assert.False(session.Integrity.Ok);
        }

        Assert.NotEmpty(Directory.GetFiles(Path.Combine(argosDir, "backups"), "argos-danada-*.db"));
    }

    [Fact]
    public void CorruptDataPagesOpenReadOnlyWithoutException()
    {
        using var tmp = new TempDir();
        InsertDocuments(tmp.Root, count: 400);

        string dbPath = Path.Combine(tmp.Root, "_argos", "argos.db");
        CorruptSecondHalf(dbPath);

        CollectionSession? session = null;
        Exception? failure = Record.Exception(() => session = CollectionSession.Open(tmp.Root));

        Assert.Null(failure);
        Assert.NotNull(session);
        using (session!)
        {
            Assert.True(session!.ReadOnly);
            Assert.False(session.Integrity.Ok);
        }
    }

    [Fact]
    public void DisposeCreatesBackupAfterChanges()
    {
        using var tmp = new TempDir();

        using (var session = CollectionSession.Open(tmp.Root))
        {
            long folder = session.Db.Catalog.EnsureFolder("A");
            session.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/one.jpg"));
            Assert.Empty(CollectionProbe.ListBackups(tmp.Root));
        }

        Assert.NotEmpty(CollectionProbe.ListBackups(tmp.Root));
    }

    [Fact]
    public void PruneKeepsSevenDailyAndUpToFourWeekly()
    {
        using var tmp = new TempDir();
        DateTime today = DateTime.Today;
        for (int i = 0; i < 30; i++)
            CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-i).AddHours(12));
        string ancient = CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-120).AddHours(12));

        using (CollectionSession.Open(tmp.Root))
        {
            // Al cerrarse hace copia y poda.
        }

        var remaining = CollectionProbe.ListBackups(tmp.Root);
        Assert.DoesNotContain(ancient, remaining);
        Assert.InRange(remaining.Count, 7, 11);

        for (int i = 0; i < 7; i++)
        {
            DateTime day = today.AddDays(-i);
            Assert.True(
                remaining.Any(path => Path.GetFileName(path).StartsWith($"argos-{day:yyyyMMdd}-", StringComparison.Ordinal)),
                $"falta una copia del día {day:yyyy-MM-dd}");
        }
    }

    [Fact]
    public void RestoreBackupKeepsSafetyCopyAndRecoversData()
    {
        using var tmp = new TempDir();
        string older = Path.Combine(CollectionsTestSupport.BackupsDir(tmp.Root),
            $"argos-{DateTime.Today.AddDays(-1):yyyyMMdd}-120000.db");

        using (var session = CollectionSession.Open(tmp.Root))
        {
            long folder = session.Db.Catalog.EnsureFolder("A");
            session.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/one.jpg"));
            Directory.CreateDirectory(CollectionsTestSupport.BackupsDir(tmp.Root));
            session.Db.BackupTo(older);
            session.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/two.jpg"));
        }

        Assert.True(File.Exists(older), "la copia anterior se perdió antes de restaurar");

        CollectionProbe.RestoreBackup(tmp.Root, older);

        string safety = Assert.Single(Directory.GetFiles(CollectionsTestSupport.BackupsDir(tmp.Root),
            "argos-antes-de-restaurar-*.db"));
        Assert.True(new FileInfo(safety).Length > 0);

        using var restored = CollectionSession.Open(tmp.Root);
        Assert.Single(restored.Db.Catalog.GetPhotos());
    }

    [Fact]
    public void NothingIsWrittenOutsideArgosFolder()
    {
        using var tmp = new TempDir();
        string userFile = Path.Combine(tmp.Root, "foto.jpg");
        File.WriteAllBytes(userFile, new byte[] { 1, 2, 3 });
        string userDir = Path.Combine(tmp.Root, "vacaciones");
        Directory.CreateDirectory(userDir);
        DateTime stamp = File.GetLastWriteTimeUtc(userFile);

        using (var session = CollectionSession.Open(tmp.Root))
        {
            long folder = session.Db.Catalog.EnsureFolder("A");
            session.Db.Catalog.InsertPhoto(Samples.Photo(folder, "A/x.jpg"));
        }

        Assert.True(Directory.Exists(CollectionsTestSupport.ArgosDir(tmp.Root)));
        Assert.True(File.Exists(userFile));
        Assert.True(Directory.Exists(userDir));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(userFile));

        string[] entries = Directory.GetFileSystemEntries(tmp.Root)
            .Select(path => Path.GetFileName(path)!)
            .ToArray();
        Assert.Equal(3, entries.Length);
        Assert.Contains("_argos", entries);
        Assert.Contains("foto.jpg", entries);
        Assert.Contains("vacaciones", entries);
    }

    [Fact]
    public void NetworkCollectionUsesDeleteJournal()
    {
        string probe = Path.GetFullPath(AppContext.BaseDirectory);
        if (!DriveKind.IsNetwork(probe))
            return; // Este equipo no tiene la colección en red; no hay nada que comprobar.

        string root = Path.Combine(Path.GetPathRoot(probe)!, "argos-guardia-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var session = CollectionSession.Open(root);
            using var cmd = session.Db.Catalog.Connection.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("delete", ((string)cmd.ExecuteScalar()!).ToLowerInvariant());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Algún fichero aún retenido; el directorio temporal se limpia luego.
            }
        }
    }

    [Fact]
    public void OpenMissingRootThrowsCollectionNotFoundException()
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "no-existe");

        Assert.Throws<CollectionNotFoundException>(() => CollectionSession.Open(missing));
    }

    [Fact]
    public void AudioDirIsCreatedOnDemand()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);

        string expected = Path.Combine(session.ArgosDir, "audio");
        Assert.Equal(expected, session.AudioDir);
        Assert.True(Directory.Exists(expected));
    }

    private static void InsertDocuments(string root, int count)
    {
        using var session = CollectionSession.Open(root);
        long folder = session.Db.Catalog.EnsureFolder("A");
        for (int i = 0; i < count; i++)
            session.Db.Catalog.InsertPhoto(Samples.Photo(folder, $"A/foto-{i:D4}.jpg"));
    }

    private static void CorruptSecondHalf(string dbPath)
    {
        long size = new FileInfo(dbPath).Length;
        long start = size / 2;
        var junk = new byte[size - start];
        Array.Fill(junk, (byte)0xFF);
        using var stream = new FileStream(dbPath, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Seek(start, SeekOrigin.Begin);
        stream.Write(junk);
    }
}
