using Argos.Core.Model;
using Argos.Core.Queries;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class PhotoFilterTests
{
    [Fact]
    public void EmptyFilterHasNoConditions()
    {
        Assert.True(new PhotoFilter().IsEmpty);
    }

    [Fact]
    public void AnyConditionMakesFilterNonEmpty()
    {
        Assert.False((new PhotoFilter { MinRating = 1 }).IsEmpty);
        Assert.False((new PhotoFilter { FolderRelPath = "A" }).IsEmpty);
        Assert.False((new PhotoFilter { RollFolders = new[] { "Caja" } }).IsEmpty);
        Assert.False((new PhotoFilter { PersonIds = new long[] { 1 } }).IsEmpty);
        Assert.False((new PhotoFilter { Picks = new[] { Pick.Accepted } }).IsEmpty);
        Assert.False((new PhotoFilter { Text = "x" }).IsEmpty);
        Assert.False((new PhotoFilter { HasNote = true }).IsEmpty);
        Assert.False((new PhotoFilter { HasAudio = true }).IsEmpty);
        Assert.False((new PhotoFilter { IncludeMissing = true }).IsEmpty);
    }

    [Fact]
    public void JsonRoundTripPreservesEveryField()
    {
        var filter = new PhotoFilter
        {
            FolderRelPath = "A/B",
            FolderRelPaths = new[] { "A/B", "C" },
            RollFolders = new[] { "Caja", "Otra" },
            RollLabel = "Película: Fomapan 100",
            IncludeSubfolders = false,
            PersonIds = new long[] { 3, 7 },
            PeopleMode = PeopleMode.Any,
            MinRating = 4,
            Picks = new[] { Pick.Accepted },
            Colors = new[] { ColorLabel.Red, ColorLabel.Blue },
            YearFrom = 1980,
            YearTo = 1989,
            Undated = true,
            PlaceId = 5,
            HasUnnamedFaces = true,
            HasNote = false,
            HasAudio = true,
            Text = "playa",
            RestrictToPhotoIds = new long[] { 9, 2 },
            IncludeMissing = true,
        };

        PhotoFilter copy = PhotoFilter.FromJson(filter.ToJson());

        Assert.Equal(filter.FolderRelPath, copy.FolderRelPath);
        Assert.Equal(filter.FolderRelPaths, copy.FolderRelPaths);
        Assert.Equal(filter.RollFolders, copy.RollFolders);
        Assert.Equal(filter.RollLabel, copy.RollLabel);
        Assert.Equal(filter.IncludeSubfolders, copy.IncludeSubfolders);
        Assert.Equal(filter.PersonIds, copy.PersonIds);
        Assert.Equal(filter.PeopleMode, copy.PeopleMode);
        Assert.Equal(filter.MinRating, copy.MinRating);
        Assert.Equal(filter.Picks, copy.Picks);
        Assert.Equal(filter.Colors, copy.Colors);
        Assert.Equal(filter.YearFrom, copy.YearFrom);
        Assert.Equal(filter.YearTo, copy.YearTo);
        Assert.Equal(filter.Undated, copy.Undated);
        Assert.Equal(filter.PlaceId, copy.PlaceId);
        Assert.Equal(filter.HasUnnamedFaces, copy.HasUnnamedFaces);
        Assert.Equal(filter.HasNote, copy.HasNote);
        Assert.Equal(filter.HasAudio, copy.HasAudio);
        Assert.Equal(filter.Text, copy.Text);
        Assert.Equal(filter.RestrictToPhotoIds, copy.RestrictToPhotoIds);
        Assert.Equal(filter.IncludeMissing, copy.IncludeMissing);
    }

    [Fact]
    public void BlankTextAndEmptyFolderDoNotCountAsConditions()
    {
        Assert.True((new PhotoFilter { Text = "   " }).IsEmpty);
        Assert.True((new PhotoFilter { FolderRelPath = "" }).IsEmpty);
    }

    [Fact]
    public void IsEmptyIsNotSerialised()
    {
        string json = new PhotoFilter { MinRating = 1 }.ToJson();

        Assert.DoesNotContain("IsEmpty", json);
    }

    [Fact]
    public void FromJsonWithNullThrowsFormatException()
    {
        var exception = Assert.Throws<FormatException>(() => PhotoFilter.FromJson(null!));

        Assert.Contains("el JSON es null", exception.Message);
    }

    [Fact]
    public void FromJsonWithInvalidTextThrowsFormatException()
    {
        var exception = Assert.Throws<FormatException>(() => PhotoFilter.FromJson("{"));

        Assert.StartsWith("El filtro guardado no es válido:", exception.Message);
    }
}
