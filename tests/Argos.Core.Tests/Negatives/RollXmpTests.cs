using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Tests.Metadata;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Propuesta 31: el espacio XMP propio y sus etiquetas de película, sin tocar las estándar.</summary>
public class RollXmpTests
{
    [Fact]
    public void TheFilmGoesToTheArgosNamespaceWithoutTouchingStandardTags()
    {
        RollLink roll = Roll();
        var photo = new Photo(1, 2, "foto-1.jpg", "4en1-009/foto-1.jpg", 0, 0, "", 0, 0, 0, 0,
            null, 0, Pick.None, ColorLabel.None, null, null, null, false, 0);

        IReadOnlyList<string> args = RollXmp.Build(photo, roll, @"C:\fotos\4en1-009\foto-1.jpg");

        Assert.DoesNotContain("-config", args);
        Assert.Contains("-XMP-argos:Camera=Yashica", args);
        Assert.Contains("-XMP-argos:Film=Fomapan 100", args);
        Assert.Contains("-XMP-argos:FilmIso=a 400", args);
        Assert.Contains("-XMP-argos:RollCode=4en1-009", args);
        Assert.DoesNotContain(args, arg => arg.StartsWith("-Model", StringComparison.Ordinal));
        Assert.DoesNotContain(args, arg => arg.StartsWith("-dc:Description", StringComparison.Ordinal));
    }

    [Fact]
    public void ARawIsWrittenInItsSidecar()
    {
        var photo = new Photo(1, 2, "foto-1.ARW", "4en1-009/foto-1.ARW", 0, 0, "", 0, 0, 0, 0,
            null, 0, Pick.None, ColorLabel.None, null, null, null, false, 0);

        IReadOnlyList<string> args = RollXmp.Build(photo, Roll(), @"C:\fotos\4en1-009\foto-1.ARW");

        Assert.Equal(@"C:\fotos\4en1-009\foto-1.ARW.xmp", args[^1]);
    }

    [Fact]
    public void AFormatWithoutMetadataHasNoOrder()
    {
        var photo = new Photo(1, 2, "foto-1.gif", "4en1-009/foto-1.gif", 0, 0, "", 0, 0, 0, 0,
            null, 0, Pick.None, ColorLabel.None, null, null, null, false, 0);

        Assert.Empty(RollXmp.Build(photo, Roll(), @"C:\fotos\4en1-009\foto-1.gif"));
    }

    [Fact]
    public async Task RealExifToolWritesAndReadsTheArgosNamespace()
    {
        string exe = ExifToolTest.Require();
        string config = FindConfig();
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("4en1-009/foto-1.jpg");
        Photo photo = tmp.Session.Db.Catalog.GetPhoto(photoId)!;
        string absolute = tmp.PathOf(photo.RelPath);

        await using var exif = new ExifToolProcess(exe, config);
        await exif.ExecuteAsync(RollXmp.Build(photo, Roll(), absolute), CancellationToken.None);
        string json = await exif.ExecuteAsync(RollXmp.Read(absolute), CancellationToken.None);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement[0];
        Assert.Equal("Yashica", root.GetProperty("Camera").GetString());
        Assert.Equal("Fomapan 100", root.GetProperty("Film").GetString());
        Assert.Equal("a 400", root.GetProperty("FilmIso").GetString());
        Assert.Equal("4en1-009", root.GetProperty("RollCode").GetString());
    }

    [Fact]
    public async Task AnUndefinedTagWarningIsAnError()
    {
        string exe = ExifToolTest.Require();
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/foto-1.jpg");
        Photo photo = tmp.Session.Db.Catalog.GetPhoto(photoId)!;
        string absolute = tmp.PathOf(photo.RelPath);

        await using var exif = new ExifToolProcess(exe);
        ExifToolException error = await Assert.ThrowsAsync<ExifToolException>(() =>
            exif.ExecuteAsync(RollXmp.Build(photo, Roll(), absolute), CancellationToken.None));

        Assert.Contains("not defined", error.Message);
    }

    private static RollLink Roll() => new("r1", "4en1-009", "Yashica", "Fomapan 100", "a 400",
        "Archivado", "35mm", "36", "", "", "", "Lab", "HC-110", "", "notas", RollLinkState.Linked,
        "4en1-009", 3, false);

    private static string FindConfig()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "tools", "exiftool", RollXmp.ConfigFileName);
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            $"No encuentro tools/exiftool/{RollXmp.ConfigFileName} desde «{AppContext.BaseDirectory}».");
    }
}
