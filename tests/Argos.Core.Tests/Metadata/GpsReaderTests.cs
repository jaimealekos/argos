using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class GpsReaderTests
{
    [Fact]
    public async Task ReadsSignedCoordinatesAndMarksMissingOrBrokenFiles()
    {
        using var tmp = MetadataTemp.Create();
        long gps = tmp.AddPhoto("A/gps.jpg");
        long noGps = tmp.AddPhoto("A/nogps.jpg");
        long corrupt = tmp.AddPhoto("A/corrupt.jpg");
        long empty = tmp.AddPhoto("A/empty.jpg");

        var fake = new FakeExifTool { Handler = args => JsonFor(args) };
        var reader = new GpsReader(tmp.Session, fake);

        int withGps = await reader.ReadPendingAsync(null, CancellationToken.None);

        Assert.Equal(1, withGps);
        Assert.Equal((1, -40.4, -3.7), tmp.Gps(gps));
        Assert.Equal((1, (double?)null, (double?)null), tmp.Gps(noGps));
        Assert.Equal(2, tmp.Gps(corrupt).GpsState);
        Assert.Equal(2, tmp.Gps(empty).GpsState);
    }

    [Fact]
    public async Task ExplicitIdsOnlyReadThosePhotos()
    {
        using var tmp = MetadataTemp.Create();
        long first = tmp.AddPhoto("A/first.jpg");
        long second = tmp.AddPhoto("A/second.jpg");
        var fake = new FakeExifTool { Handler = args => JsonFor(args) };
        var reader = new GpsReader(tmp.Session, fake);

        await reader.ReadAsync(new[] { first }, null, CancellationToken.None);

        Assert.Equal(1, tmp.Gps(first).GpsState);
        Assert.Equal(0, tmp.Gps(second).GpsState);
    }

    [Fact]
    public async Task RealExifToolReadsGpsFromCopies()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long gps = tmp.AddPhoto("A/gps.jpg");
        long noGps = tmp.AddPhoto("A/nogps.jpg");

        await using (var writer = new ExifToolProcess(exe))
        {
            await writer.ExecuteAsync(new[]
            {
                "-overwrite_original", "-m",
                "-GPSLatitude=40.4168", "-GPSLatitudeRef=N",
                "-GPSLongitude=3.7038", "-GPSLongitudeRef=W",
                tmp.PathOf("A/gps.jpg"),
            }, CancellationToken.None);

            var reader = new GpsReader(tmp.Session, writer);
            int withGps = await reader.ReadPendingAsync(null, CancellationToken.None);

            Assert.Equal(1, withGps);
            (int state, double? lat, double? lon) = tmp.Gps(gps);
            Assert.Equal(1, state);
            Assert.NotNull(lat);
            Assert.NotNull(lon);
            Assert.Equal(40.4168, lat!.Value, 4);
            Assert.Equal(-3.7038, lon!.Value, 4);
            Assert.Equal((1, (double?)null, (double?)null), tmp.Gps(noGps));
        }
    }

    private static string JsonFor(IReadOnlyList<string> args)
    {
        List<string> paths = args.Where(Path.IsPathRooted).ToList();
        if (paths.Any(path => path.EndsWith("corrupt.jpg", StringComparison.OrdinalIgnoreCase)))
            throw new ExifToolException("El fichero no es una imagen legible.");

        var entries = new List<Dictionary<string, object?>>();
        foreach (string path in paths)
        {
            var entry = new Dictionary<string, object?> { ["SourceFile"] = path };
            if (Path.GetFileName(path).Equals("gps.jpg", StringComparison.OrdinalIgnoreCase))
            {
                entry["GPSLatitude"] = 40.4;
                entry["GPSLatitudeRef"] = "S";
                entry["GPSLongitude"] = 3.7;
                entry["GPSLongitudeRef"] = "W";
            }
            else if (!Path.GetFileName(path).Equals("empty.jpg", StringComparison.OrdinalIgnoreCase))
            {
                entry["FileType"] = "JPEG";
            }
            entries.Add(entry);
        }
        return JsonSerializer.Serialize(entries);
    }
}
