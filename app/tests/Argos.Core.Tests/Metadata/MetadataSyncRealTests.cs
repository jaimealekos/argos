using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class MetadataSyncRealTests
{
    [Fact]
    public async Task ThreeEditedPhotosAreWrittenBackedUpAndTheScannerSeesNoChange()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long first = tmp.AddPhoto("A/1.jpg");
        long second = tmp.AddPhoto("A/2.jpg");
        long third = tmp.AddPhoto("A/3.jpg");

        await using var exif = new ExifToolProcess(exe);
        var sync = new MetadataSync(tmp.Session, exif, new MetadataBackup(tmp.Session, exif));

        tmp.Session.Db.Catalog.SetRating(new[] { first, second, third }, 4);
        tmp.Session.Db.Catalog.SetColor(new[] { first, second, third }, ColorLabel.Blue);
        tmp.Session.Db.Catalog.SetPick(new[] { first, second, third }, Pick.Accepted);
        tmp.Session.Db.Catalog.SetTaken(first, "1989-01-01T00:00:00");
        Assert.Equal(3, tmp.DirtyCount());

        SyncProgress result = await sync.RunOnceAsync(null, CancellationToken.None);

        Assert.Equal(3, result.Total);
        Assert.Equal(3, result.Done);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, sync.PendingCount());
        Assert.Equal(0, tmp.DirtyCount());
        foreach (string name in new[] { "1.jpg", "2.jpg", "3.jpg" })
        {
            string exv = Path.Combine(tmp.Session.ArgosDir, "respaldo-metadatos", "A", name + ".exv");
            Assert.True(File.Exists(exv), $"Falta el respaldo {exv}");
        }
        Assert.Equal(4, File.ReadAllLines(
            Path.Combine(tmp.Session.ArgosDir, "respaldo-metadatos", "manifiesto.csv")).Length);

        JsonElement written = await ReadJsonAsync(exif, tmp.PathOf("A/1.jpg"),
            "-XMP-xmp:Rating", "-XMP-xmp:Label", "-XMP-digiKam:PickLabel", "-DateTimeOriginal");
        Assert.Equal(4, written.GetProperty("Rating").GetInt32());
        Assert.Equal("Blue", written.GetProperty("Label").GetString());
        Assert.Equal(3, written.GetProperty("PickLabel").GetInt32());
        Assert.Equal("1989:01:01 00:00:00", written.GetProperty("DateTimeOriginal").GetString());

        ScanReport report = await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);
        Assert.Equal(3, report.Unchanged);
        Assert.Equal(0, report.Updated);
        Assert.Equal(0, report.Added);
    }

    [Fact]
    public async Task RenamingAndUndoingThePersonRewritesTheRegionName()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long photo = tmp.AddPhoto("A/a.jpg", width: 100, height: 80);
        long person = tmp.Session.Db.Catalog.CreatePerson("Ana");
        tmp.Session.Db.Catalog.InsertFace(new NewFace(photo, new NormRect(0.1, 0.2, 0.2, 0.3), person,
            FaceState.Confirmed, FaceSource.Manual, null));

        await using var exif = new ExifToolProcess(exe);
        var sync = new MetadataSync(tmp.Session, exif, new MetadataBackup(tmp.Session, exif));

        await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal("Ana", await ReadRegionNameAsync(exif, tmp.PathOf("A/a.jpg")));

        tmp.Session.Db.Catalog.RenamePerson(person, "Ana María");
        Assert.Equal(1, tmp.DirtyCount());
        await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal("Ana María", await ReadRegionNameAsync(exif, tmp.PathOf("A/a.jpg")));

        tmp.Session.Db.Undo.Undo();
        Assert.Equal(1, tmp.DirtyCount());
        await sync.RunOnceAsync(null, CancellationToken.None);
        Assert.Equal("Ana", await ReadRegionNameAsync(exif, tmp.PathOf("A/a.jpg")));
    }

    private static async Task<JsonElement> ReadJsonAsync(ExifToolProcess exif, string path, params string[] tags)
    {
        var args = new List<string> { "-json" };
        args.AddRange(tags);
        args.Add(path);
        string json = await exif.ExecuteAsync(args, CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement[0].Clone();
    }

    private static async Task<string?> ReadRegionNameAsync(ExifToolProcess exif, string path)
    {
        string json = await exif.ExecuteAsync(new[]
        {
            "-struct", "-json", "-XMP-mwg-rs:RegionInfo", path,
        }, CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement[0];
        JsonElement region = root.GetProperty("RegionInfo");
        JsonElement list = region.GetProperty("RegionList");
        return list[0].GetProperty("Name").GetString();
    }
}
