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

public class MetadataEraserTests
{
    [Fact]
    public void OwnFileDateArgsClearEveryDateSpace()
    {
        Photo photo = PhotoOf("A/a.jpg");

        IReadOnlyList<string> args = MetadataEraseArgs.Build(photo, @"C:\fotos\A\a.jpg",
            new[] { MetadataGroup.Date });

        Assert.Contains("-AllDates=", args);
        Assert.Contains("-XMP-photoshop:DateCreated=", args);
        Assert.Contains("-XMP-exif:DateTimeOriginal=", args);
        Assert.Contains("-XMP-xmp:CreateDate=", args);
        Assert.Contains("-IPTC:DateCreated=", args);
        Assert.Contains("-IPTC:TimeCreated=", args);
        Assert.DoesNotContain(args, arg => arg.StartsWith("-gps:", StringComparison.Ordinal));
        Assert.Equal(@"C:\fotos\A\a.jpg", args[^1]);
    }

    [Fact]
    public void SidecarDateArgsOnlyTouchXmp()
    {
        Photo photo = PhotoOf("A/a.ARW");

        IReadOnlyList<string> args = MetadataEraseArgs.Build(photo, @"C:\fotos\A\a.ARW",
            new[] { MetadataGroup.Date });

        Assert.Contains("-XMP-photoshop:DateCreated=", args);
        Assert.Contains("-XMP-exif:DateTimeOriginal=", args);
        Assert.Contains("-XMP-xmp:CreateDate=", args);
        Assert.DoesNotContain("-AllDates=", args);
        Assert.DoesNotContain("-IPTC:DateCreated=", args);
        Assert.DoesNotContain("-IPTC:TimeCreated=", args);
        Assert.Equal(@"C:\fotos\A\a.ARW.xmp", args[^1]);
    }

    [Fact]
    public void OwnFileLocationArgsClearExifAndXmpGps()
    {
        Photo photo = PhotoOf("A/a.jpg");

        IReadOnlyList<string> args = MetadataEraseArgs.Build(photo, @"C:\fotos\A\a.jpg",
            new[] { MetadataGroup.Location });

        Assert.Contains("-gps:all=", args);
        Assert.Contains("-XMP-exif:GPS*=", args);
        Assert.DoesNotContain(args, arg => arg.StartsWith("-AllDates", StringComparison.Ordinal));
    }

    [Fact]
    public void SidecarLocationArgsOnlyTouchXmpGps()
    {
        Photo photo = PhotoOf("A/a.ARW");

        IReadOnlyList<string> args = MetadataEraseArgs.Build(photo, @"C:\fotos\A\a.ARW",
            new[] { MetadataGroup.Location });

        Assert.Contains("-XMP-exif:GPS*=", args);
        Assert.DoesNotContain("-gps:all=", args);
        Assert.Equal(@"C:\fotos\A\a.ARW.xmp", args[^1]);
    }

    [Fact]
    public void RatingNeedsNoFileArguments()
    {
        Photo photo = PhotoOf("A/a.jpg", rating: 4);

        IReadOnlyList<string> args = MetadataEraseArgs.Build(photo, @"C:\fotos\A\a.jpg",
            new[] { MetadataGroup.Rating });

        Assert.Empty(args);
    }

    [Fact]
    public async Task WriteFailureLeavesTheCatalogIntact()
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");
        tmp.Session.Db.Catalog.SetLocation(photoId, 40.4, -3.7);
        tmp.Session.Db.Catalog.SetRating(new[] { photoId }, 4);

        var fake = new FakeExifTool
        {
            Handler = args => args[^1].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? throw new ExifToolException("El fichero está bloqueado por otro programa.")
                : Backup(args),
        };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date, MetadataGroup.Location, MetadataGroup.Rating },
            null, CancellationToken.None);

        Assert.Equal(0, summary.Deleted);
        Assert.Equal(1, summary.Failed);
        Assert.Contains("bloqueado", summary.FirstError);
        Photo photo = tmp.Session.Db.Catalog.GetPhoto(photoId)!;
        Assert.Equal("1989-08-11T13:00:00", photo.Taken);
        Assert.Equal(4, photo.Rating);
        (int _, double? lat, double? lon) = tmp.Gps(photoId);
        Assert.Equal(40.4, lat);
        Assert.Equal(-3.7, lon);
    }

    [Fact]
    public async Task DamagedExifIsRebuiltOnceAndTheEraseIsRetried()
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");

        var erases = 0;
        var fake = new FakeExifTool
        {
            Handler = args =>
            {
                if (!args.Contains("-AllDates="))
                    return Backup(args);
                return ++erases == 1
                    ? throw new ExifToolException("orden completa", "Error: Bad SubIFD offset for ProfileGainTableMap")
                    : string.Empty;
            },
        };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date }, null, CancellationToken.None);

        Assert.Equal(1, summary.Deleted);
        Assert.Equal(2, erases);
        Assert.Contains(fake.Calls, call => call.Contains("-exif:all=") && call.Contains("-tagsfromfile"));
        Assert.Null(tmp.Session.Db.Catalog.GetPhoto(photoId)!.Taken);
    }

    [Fact]
    public async Task WriteFailureShowsExifToolReasonWithoutTheCommand()
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");

        var fake = new FakeExifTool
        {
            Handler = args => args.Contains("-AllDates=")
                ? throw new ExifToolException("ExifTool falló con la orden «-AllDates= …»", "Error: fichero de solo lectura")
                : Backup(args),
        };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date }, null, CancellationToken.None);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("a.jpg: Error: fichero de solo lectura", summary.FirstError);
        Assert.DoesNotContain(fake.Calls, call => call.Contains("-exif:all="));
    }

    [Theory]
    [InlineData("Error: Bad SubIFD offset for ProfileGainTableMap", true)]
    [InlineData("Warning: Bad offset for SubIFD ProfileGainTableMap", true)]
    [InlineData("Error: fichero de solo lectura", false)]
    public void OnlyDamagedSubIfdErrorsAreRepairable(string reason, bool expected) =>
        Assert.Equal(expected, ExifRepair.IsRepairable(reason));

    [Fact]
    public async Task EraseClearsTheCatalogAndReportsTheChangedPhoto()
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");
        tmp.Session.Db.Catalog.SetLocation(photoId, 40.4, -3.7);
        tmp.Session.Db.Catalog.SetRating(new[] { photoId }, 4);
        tmp.Session.Db.Catalog.SetPick(new[] { photoId }, Pick.Accepted);
        tmp.Session.Db.Catalog.SetColor(new[] { photoId }, ColorLabel.Red);

        var fake = new FakeExifTool { Handler = args => Backup(args) };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date, MetadataGroup.Location, MetadataGroup.Rating },
            null, CancellationToken.None);

        Assert.Equal(1, summary.Deleted);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(new[] { photoId }, summary.ChangedPhotoIds);
        Photo photo = tmp.Session.Db.Catalog.GetPhoto(photoId)!;
        Assert.Null(photo.Taken);
        Assert.Equal(0, photo.Rating);
        Assert.Equal(Pick.None, photo.Pick);
        Assert.Equal(ColorLabel.None, photo.Color);
        (int state, double? lat, double? lon) = tmp.Gps(photoId);
        Assert.Null(lat);
        Assert.Null(lon);
        Assert.Equal(1, state);
        Assert.Equal(2, fake.Calls.Count);
        Assert.Contains("-AllDates=", fake.Calls[1]);
        Assert.Contains("-gps:all=", fake.Calls[1]);
    }

    [Fact]
    public async Task RawPhotosKeepTheirDateAndLocationBecauseTheOriginalIsNeverTouched()
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto("A/a.ARW");
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");
        tmp.Session.Db.Catalog.SetLocation(photoId, 40.4, -3.7);

        var fake = new FakeExifTool();
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date, MetadataGroup.Location },
            null, CancellationToken.None);

        Assert.Equal(0, summary.Deleted);
        Assert.Equal(0, summary.Failed);
        Assert.Empty(fake.Calls);
        Assert.Equal("1989-08-11T13:00:00", tmp.Session.Db.Catalog.GetPhoto(photoId)!.Taken);
        (_, double? lat, _) = tmp.Gps(photoId);
        Assert.Equal(40.4, lat);
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheRest()
    {
        using var tmp = MetadataTemp.Create();
        long good = tmp.AddPhoto("A/good.jpg");
        long bad = tmp.AddPhoto("A/bad.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { good, bad }, "1989-08-11T13:00:00");

        var fake = new FakeExifTool { Handler = args => BackupOrThrow(args) };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { good, bad },
            new[] { MetadataGroup.Date }, null, CancellationToken.None);

        Assert.Equal(1, summary.Deleted);
        Assert.Equal(1, summary.Failed);
        Assert.Null(tmp.Session.Db.Catalog.GetPhoto(good)!.Taken);
        Assert.Equal("1989-08-11T13:00:00", tmp.Session.Db.Catalog.GetPhoto(bad)!.Taken);
    }

    [Theory]
    [InlineData("A/a.srw")]
    [InlineData("A/a.webp")]
    public async Task RawAndUnwritableFormatsNeverCallExifTool(string rel)
    {
        using var tmp = MetadataTemp.Create();
        long photoId = tmp.AddPhoto(rel);
        tmp.Session.Db.Catalog.SetTaken(new[] { photoId }, "1989-08-11T13:00:00");
        tmp.Session.Db.Catalog.SetLocation(photoId, 40.4, -3.7);

        var fake = new FakeExifTool();
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { photoId },
            new[] { MetadataGroup.Date, MetadataGroup.Location }, null, CancellationToken.None);

        Assert.NotEqual(MetadataEraseBlock.None,
            MetadataEraseRules.BlockFor(Path.GetFileName(rel)));
        Assert.Empty(fake.Calls);
        Assert.Equal(0, summary.Deleted);
        Assert.Equal("1989-08-11T13:00:00", tmp.Session.Db.Catalog.GetPhoto(photoId)!.Taken);
        (_, double? lat, _) = tmp.Gps(photoId);
        Assert.Equal(40.4, lat);
    }

    [Fact]
    public async Task CancellingMidwayReturnsThePhotosAlreadyErased()
    {
        using var tmp = MetadataTemp.Create();
        long first = tmp.AddPhoto("A/1.jpg");
        long second = tmp.AddPhoto("A/2.jpg");
        tmp.Session.Db.Catalog.SetTaken(new[] { first, second }, "1989-08-11T13:00:00");

        using var cts = new CancellationTokenSource();
        var fake = new FakeExifTool
        {
            Handler = args =>
            {
                string result = Backup(args);
                if (args[^1].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    cts.Cancel();
                return result;
            },
        };
        var eraser = new MetadataEraser(tmp.Session,
            new MetadataSync(tmp.Session, fake, new MetadataBackup(tmp.Session, fake)));

        MetadataEraseSummary summary = await eraser.EraseAsync(new[] { first, second },
            new[] { MetadataGroup.Date }, null, cts.Token);

        Assert.Equal(1, summary.Deleted);
        Assert.Equal(new[] { first }, summary.ChangedPhotoIds);
        Assert.Null(tmp.Session.Db.Catalog.GetPhoto(first)!.Taken);
        Assert.Equal("1989-08-11T13:00:00", tmp.Session.Db.Catalog.GetPhoto(second)!.Taken);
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

    private static Photo PhotoOf(string rel, int rating = 0, Pick pick = Pick.None,
        ColorLabel color = ColorLabel.None) =>
        new(1, 1, Path.GetFileName(rel), rel, 10, 0, "hash", 100, 80, 1, 0, null,
            rating, pick, color, null, null, null, false, 0);
}
