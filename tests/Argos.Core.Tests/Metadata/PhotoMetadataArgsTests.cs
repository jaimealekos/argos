using System;
using System.Collections.Generic;
using System.Linq;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class PhotoMetadataArgsTests
{
    [Fact]
    public void YearOnlyDateWritesJanuaryFirstAndClearsPeople()
    {
        Photo photo = PhotoOf("A/a.jpg", taken: "1989-01-01T00:00:00", rating: 4, pick: Pick.Accepted,
            color: ColorLabel.Red);

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), Array.Empty<string>(), @"C:\fotos\A\a.jpg");

        Assert.Contains("-AllDates=1989:01:01 00:00:00", args);
        Assert.Contains("-XMP-photoshop:DateCreated=1989:01:01 00:00:00", args);
        Assert.Contains("-xmp:Rating=4", args);
        Assert.Contains("-xmp:Label=Red", args);
        Assert.Contains("-XMP-digiKam:ColorLabel=1", args);
        Assert.Contains("-XMP-digiKam:PickLabel=3", args);
        Assert.Contains("-XMP-mwg-rs:RegionInfo=", args);
        Assert.Contains("-XMP-iptcExt:PersonInImage=", args);
        Assert.Contains("-XMP-digiKam:TagsList=", args);
        Assert.Equal(@"C:\fotos\A\a.jpg", args[^1]);
        Assert.DoesNotContain(args, arg => arg.StartsWith("-XMP-mwg-rs:RegionInfo={", StringComparison.Ordinal));
    }

    [Fact]
    public void NullDateWritesNoDateTags()
    {
        Photo photo = PhotoOf("A/a.jpg", taken: null);

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), Array.Empty<string>(), @"C:\fotos\A\a.jpg");

        Assert.DoesNotContain(args, arg => arg.StartsWith("-AllDates", StringComparison.Ordinal));
        Assert.DoesNotContain(args, arg => arg.StartsWith("-XMP-photoshop:DateCreated", StringComparison.Ordinal));
        Assert.DoesNotContain(args, arg => arg.StartsWith("-XMP-exif:DateTimeOriginal", StringComparison.Ordinal));
        Assert.DoesNotContain(args, arg => arg.StartsWith("-XMP-xmp:CreateDate", StringComparison.Ordinal));
    }

    [Fact]
    public void StructureSpecialCharactersAreEscapedWithPipe()
    {
        Photo photo = PhotoOf("A/a.jpg", taken: null);
        var regions = new List<(string Name, NormRect Rect)>
        {
            ("Pérez, Ana", new NormRect(0.1, 0.2, 0.2, 0.3)),
        };

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo, regions, Array.Empty<string>(), @"C:\fotos\A\a.jpg");

        string region = Assert.Single(args, arg => arg.StartsWith("-XMP-mwg-rs:RegionInfo={", StringComparison.Ordinal));
        Assert.Contains("Name=Pérez|, Ana", region);
    }

    [Fact]
    public void TwoPeopleWithOrientationSixWriteRegionsAndNames()
    {
        Photo photo = PhotoOf("A/a.jpg", taken: "1989-08-11T13:00:00", width: 4000, height: 3000,
            orientation: 6);
        var regions = new List<(string Name, NormRect Rect)>
        {
            ("Ana", new NormRect(0.1, 0.2, 0.2, 0.3)),
            ("Luis", new NormRect(0.5, 0.2, 0.2, 0.3)),
        };

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo, regions, Array.Empty<string>(), @"C:\fotos\A\a.jpg");

        string region = Assert.Single(args, arg => arg.StartsWith("-XMP-mwg-rs:RegionInfo={", StringComparison.Ordinal));
        Assert.Contains("AppliedToDimensions={W=4000,H=3000,Unit=pixel}", region);
        Assert.Contains("RegionList=[{Name=Ana,Type=Face,Area={X=0.2,Y=0.35,W=0.2,H=0.3,Unit=normalized}}", region);
        Assert.Contains("{Name=Luis,Type=Face,Area={X=0.6,Y=0.35,W=0.2,H=0.3,Unit=normalized}}", region);
        Assert.Contains("-XMP-iptcExt:PersonInImage+=Ana", args);
        Assert.Contains("-XMP-iptcExt:PersonInImage+=Luis", args);
        Assert.Contains("-XMP-digiKam:TagsList+=People/Ana", args);
        Assert.Contains("-XMP-digiKam:TagsList+=People/Luis", args);
    }

    [Theory]
    [InlineData("", "", "", "", "")]
    [InlineData("España", "España", "", "", "")]
    [InlineData("España|Madrid|Casa", "España", "Madrid", "Casa", "")]
    [InlineData("España|Madrid|Casa|Barrio|Calle", "España", "Madrid", "Casa", "Barrio › Calle")]
    public void PlaceLevelsFillTheStandardFieldsAndClearTheMissingOnes(string joined, string country,
        string state, string city, string location)
    {
        Photo photo = PhotoOf("A/a.jpg", taken: null);
        string[] levels = joined.Length == 0 ? Array.Empty<string>() : joined.Split('|');

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), levels, @"C:\fotos\A\a.jpg");

        Assert.Contains("-XMP-photoshop:Country=" + country, args);
        Assert.Contains("-XMP-photoshop:State=" + state, args);
        Assert.Contains("-XMP-photoshop:City=" + city, args);
        Assert.Contains("-XMP-iptcCore:Location=" + location, args);
    }

    [Fact]
    public void RawSidecarAlsoGetsThePlaceFields()
    {
        Photo photo = PhotoOf("A/a.ARW", taken: null);

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), new[] { "España", "Madrid", "Casa" }, @"C:\fotos\A\a.ARW");

        Assert.Contains("-XMP-photoshop:Country=España", args);
        Assert.Contains("-XMP-photoshop:State=Madrid", args);
        Assert.Contains("-XMP-photoshop:City=Casa", args);
        Assert.Contains("-XMP-iptcCore:Location=", args);
        Assert.Equal(@"C:\fotos\A\a.ARW.xmp", args[^1]);
    }

    [Fact]
    public void RawWritesSidecarAndXmpDates()
    {
        Photo photo = PhotoOf("A/a.ARW", taken: "1989-08-11T13:00:00");

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), Array.Empty<string>(), @"C:\fotos\A\a.ARW");

        Assert.Contains("-XMP-exif:DateTimeOriginal=1989:08:11 13:00:00", args);
        Assert.Contains("-XMP-xmp:CreateDate=1989:08:11 13:00:00", args);
        Assert.DoesNotContain(args, arg => arg.StartsWith("-AllDates", StringComparison.Ordinal));
        Assert.Equal(@"C:\fotos\A\a.ARW.xmp", args[^1]);
    }

    [Fact]
    public void UnsupportedFormatReturnsNoArguments()
    {
        Photo photo = PhotoOf("A/a.bmp", taken: null);

        IReadOnlyList<string> args = PhotoMetadataArgs.Build(photo,
            Array.Empty<(string, NormRect)>(), Array.Empty<string>(), @"C:\fotos\A\a.bmp");

        Assert.Empty(args);
    }

    private static Photo PhotoOf(string rel, string? taken, int width = 100, int height = 80, int orientation = 1,
        int rating = 0, Pick pick = Pick.None, ColorLabel color = ColorLabel.None) =>
        new(1, 1, System.IO.Path.GetFileName(rel), rel, 10, 0, "hash", width, height, orientation, 0, taken,
            rating, pick, color, null, null, null, false, 0);
}
