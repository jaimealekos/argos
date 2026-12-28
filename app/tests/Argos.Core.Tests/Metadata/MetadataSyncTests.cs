using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class MetadataSyncTests
{
    [Fact]
    public async Task UnsupportedFormatIsRejectedWithoutCallingExifTool()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.bmp");
        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 4);
        var fake = new FakeExifTool();
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        SyncProgress result = await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(1, result.Done);
        Assert.Equal(1, result.Failed);
        Assert.Empty(fake.Calls);
        Assert.Equal(0, sync.PendingCount());
        (int attempts, string? error) = tmp.Dirty(photo);
        Assert.Equal(5, attempts);
        Assert.Contains("formato sin escritura de metadatos", error);
    }

    [Fact]
    public async Task OneFailureIncrementsAttemptsAndTheOtherPhotoIsWritten()
    {
        using var tmp = MetadataTemp.Create();
        long good = tmp.AddPhoto("A/good.jpg");
        long bad = tmp.AddPhoto("A/bad.jpg");
        tmp.Session.Db.Catalog.SetRating(new[] { good }, 5);
        tmp.Session.Db.Catalog.SetRating(new[] { bad }, 3);

        var fake = new FakeExifTool { Handler = args => BackupOrThrow(args) };
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        SyncProgress result = await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(2, result.Total);
        Assert.Equal(2, result.Done);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, sync.PendingCount());
        Assert.Equal(-1, tmp.Dirty(good).Attempts);
        (int attempts, string? error) = tmp.Dirty(bad);
        Assert.Equal(1, attempts);
        Assert.Contains("bloqueado", error);
    }

    [Fact]
    public async Task SuccessEmptiesTheQueueAndRunsBackupBeforeWriting()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 5);

        var fake = new FakeExifTool { Handler = args => Backup(args) };
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        SyncProgress result = await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(1, result.Done);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, sync.PendingCount());
        Assert.Equal(2, fake.Calls.Count);
        Assert.Contains(fake.Calls[0], arg => arg.EndsWith(".exv", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(tmp.PathOf("A/a.jpg"), fake.Calls[1][^1]);
        Assert.True(File.Exists(Path.Combine(tmp.Session.ArgosDir, "respaldo-metadatos", "manifiesto.csv")));
    }

    [Fact]
    public async Task PendingCountIgnoresPhotosThatAlreadyFailedFiveTimes()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 5);
        using (var cmd = tmp.Session.Db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE metadata_dirty SET attempts = 5;";
            cmd.ExecuteNonQuery();
        }

        var fake = new FakeExifTool();
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        Assert.Equal(0, sync.PendingCount());
        SyncProgress result = await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal(0, result.Total);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task EditDuringWriteKeepsTheRowForTheNextPass()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 5);
        long firstRev = tmp.DirtyRev(photo);

        var fake = new FakeExifTool
        {
            Handler = args =>
            {
                Backup(args);
                if (args[^1].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    tmp.Session.Db.Catalog.SetRating(new[] { photo }, 2);
                return string.Empty;
            },
        };
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(1, sync.PendingCount());
        Assert.Equal(firstRev + 1, tmp.DirtyRev(photo));
        Assert.Equal(0, tmp.Dirty(photo).Attempts);

        fake.Handler = args => Backup(args);
        await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal(0, sync.PendingCount());
    }

    [Fact]
    public async Task EditingAgainResetsAttemptsAndMarksThePhoto()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 5);
        using (var cmd = tmp.Session.Db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE metadata_dirty SET attempts = 5;";
            cmd.ExecuteNonQuery();
        }

        tmp.Session.Db.Catalog.SetRating(new[] { photo }, 4);

        var fake = new FakeExifTool { Handler = args => Backup(args) };
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));
        Assert.Equal(1, sync.PendingCount());
        Assert.Equal(0, tmp.Dirty(photo).Attempts);

        await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal(0, sync.PendingCount());
    }

    [Fact]
    public async Task ChangingThePlaceMarksThePhotoAndWritesThePlaceTags()
    {
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg");
        long place = tmp.Session.Db.Catalog.EnsurePlace(new[] { "España", "Madrid", "Casa", "Barrio" });
        tmp.Session.Db.Catalog.SetPhotoPlace(new[] { photo }, place);

        Assert.Equal(1, tmp.DirtyRev(photo));
        Assert.Equal(0, tmp.Dirty(photo).Attempts);

        var fake = new FakeExifTool { Handler = args => Backup(args) };
        var sync = new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake));

        await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(0, sync.PendingCount());
        IReadOnlyList<string> args = fake.Calls[^1];
        Assert.Contains("-XMP-photoshop:Country=España", args);
        Assert.Contains("-XMP-photoshop:State=Madrid", args);
        Assert.Contains("-XMP-photoshop:City=Casa", args);
        Assert.Contains("-XMP-iptcCore:Location=Barrio", args);

        tmp.Session.Db.Catalog.SetPhotoPlace(new[] { photo }, null);
        Assert.Equal(1, tmp.DirtyRev(photo));
        Assert.Equal(0, tmp.Dirty(photo).Attempts);

        await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(0, sync.PendingCount());
        args = fake.Calls[^1];
        Assert.Contains("-XMP-photoshop:Country=", args);
        Assert.Contains("-XMP-photoshop:State=", args);
        Assert.Contains("-XMP-photoshop:City=", args);
        Assert.Contains("-XMP-iptcCore:Location=", args);
    }

    private static string BackupOrThrow(IReadOnlyList<string> args)
    {
        if (args[^1].EndsWith("bad.jpg", StringComparison.OrdinalIgnoreCase))
            throw new ExifToolException("El fichero está bloqueado por otro programa.");
        return Backup(args);
    }

    private static string Backup(IReadOnlyList<string> args)
    {
        for (int index = 0; index < args.Count - 1; index++)
        {
            if (args[index] == "-o")
                File.WriteAllText(args[index + 1], "metadatos");
        }
        return string.Empty;
    }
}
