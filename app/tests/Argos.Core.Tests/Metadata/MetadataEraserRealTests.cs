using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Argos.Core.Scanning;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class MetadataEraserRealTests
{
    [Fact]
    public async Task EraseRemovesDateAndGpsAndTheScannerDoesNotRecoverThem()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg", taken: "2001:02:03 04:05:06");
        string path = tmp.PathOf("A/a.jpg");

        await using var exif = new ExifToolProcess(exe);
        await exif.ExecuteAsync(new List<string>
        {
            "-overwrite_original",
            "-m",
            "-charset", "filename=utf8",
            "-GPSLatitude=40.4168",
            "-GPSLongitude=-3.7038",
            "-GPSLatitudeRef=N",
            "-GPSLongitudeRef=W",
            path,
        }, CancellationToken.None);

        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "2001-02-03T04:05:06");
        tmp.Session.Db.Catalog.SetLocation(photoId, 40.4168, -3.7038);

        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, exif, new MetadataBackup(tmp.Session, exif)));
        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date, MetadataGroup.Location }, null, CancellationToken.None);

        Assert.Equal(1, summary.Deleted);
        Assert.Equal(0, summary.Failed);

        JsonElement written = await ReadJsonAsync(exif, path,
            "-GPSLatitude", "-GPSLongitude", "-DateTimeOriginal", "-XMP-exif:DateTimeOriginal",
            "-XMP-xmp:CreateDate", "-XMP-photoshop:DateCreated", "-IPTC:DateCreated", "-IPTC:TimeCreated");
        foreach (string name in new[]
                 {
                     "GPSLatitude", "GPSLongitude", "DateTimeOriginal", "CreateDate", "DateCreated",
                     "TimeCreated",
                 })
        {
            Assert.False(written.TryGetProperty(name, out _), $"Queda {name} en el fichero.");
        }

        // Fuerza un reescaneo del fichero: el catálogo ya no coincide con el tamaño real.
        using (var cmd = tmp.Session.Db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE photos SET size = 0;";
            cmd.ExecuteNonQuery();
        }

        ScanReport report = await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);
        Assert.Equal(1, report.Updated);
        Assert.Null(tmp.Session.Db.Catalog.GetPhoto(photoId)!.Taken);

        var gps = new GpsReader(tmp.Session, exif);
        int withGps = await gps.ReadAsync(new[] { photoId }, null, CancellationToken.None);
        Assert.Equal(0, withGps);
        (int state, double? lat, double? lon) = tmp.Gps(photoId);
        Assert.Null(lat);
        Assert.Null(lon);
        Assert.Equal(1, state);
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
}
