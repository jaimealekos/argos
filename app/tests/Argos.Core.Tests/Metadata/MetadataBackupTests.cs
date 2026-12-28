using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class MetadataBackupTests
{
    [Fact]
    public async Task RealExifToolBackupCanBeRestored()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg");
        string photoPath = tmp.PathOf("A/a.jpg");

        await using var exif = new ExifToolProcess(exe);
        await exif.ExecuteAsync(new[] { "-overwrite_original", "-m", "-xmp:Rating=4", photoPath },
            CancellationToken.None);

        Photo photo = tmp.Session.Db.Catalog.GetPhoto(photoId)!;
        var backup = new MetadataBackup(tmp.Session, exif);
        await backup.EnsureBackupAsync(photo, CancellationToken.None);
        await backup.EnsureBackupAsync(photo, CancellationToken.None);

        string exv = Path.Combine(tmp.Session.ArgosDir, "respaldo-metadatos", "A", "a.jpg.exv");
        Assert.True(File.Exists(exv), $"Falta el respaldo {exv}");
        string manifest = Path.Combine(tmp.Session.ArgosDir, "respaldo-metadatos", "manifiesto.csv");
        Assert.Equal(2, File.ReadAllLines(manifest).Length);

        await exif.ExecuteAsync(new[] { "-overwrite_original", "-m", "-xmp:Rating=1", photoPath },
            CancellationToken.None);
        await exif.ExecuteAsync(new[]
        {
            "-overwrite_original", "-m", "-tagsfromfile", exv, "-all:all", photoPath,
        }, CancellationToken.None);

        string json = await exif.ExecuteAsync(new[] { "-json", "-xmp:Rating", photoPath }, CancellationToken.None);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(4, document.RootElement[0].GetProperty("Rating").GetInt32());
    }
}
