using System.Windows;
using System.Windows.Controls;
using Argos.App.Browser;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Medidas y texto del lomo de año (docs/DISENO.md §15.3) y reconocimiento del lomo en el clic de la
/// rejilla (tarea 51): un clic que empieza sobre un lomo no limpia la selección.
/// </summary>
public class YearSpineCellTests
{
    [Theory]
    [InlineData(96, 80)]
    [InlineData(128, 112)]
    [InlineData(160, 144)]
    [InlineData(200, 184)]
    [InlineData(256, 240)]
    [InlineData(320, 304)]
    [InlineData(144, 128)]
    public void ApplyCellSize_SpineHeightIsTheCellSizeMinus16(double cellSize, double expectedHeight)
    {
        var spine = YearSpineCell.Create(1968, 10, cellSize);

        Assert.Equal(expectedHeight, spine.SpineHeight);
    }

    [Theory]
    [InlineData(96, 28, 12, 0)]
    [InlineData(128, 32, 14, 1)]
    [InlineData(160, 36, 16, 2)]
    [InlineData(200, 40, 18, 2)]
    [InlineData(256, 44, 21, 2)]
    [InlineData(320, 48, 24, 2)]
    public void ApplyCellSize_WidthDigitsAndRibsComeFromTheStep(double cellSize, double width, double fontSize, int ribs)
    {
        var spine = YearSpineCell.Create(1968, 10, cellSize);

        Assert.Equal(width, spine.SpineWidth);
        Assert.Equal(fontSize, spine.YearFontSize);
        Assert.Equal(ribs, spine.RibCount);
        Assert.Equal(ribs > 1, spine.HasTwoRibs);
    }

    [Fact]
    public void ApplyCellSize_ZoomRecalculatesTheHeight()
    {
        var spine = YearSpineCell.Create(1968, 10, 96);

        spine.ApplyCellSize(200);

        Assert.Equal(184, spine.SpineHeight);
        Assert.Equal(40, spine.SpineWidth);
    }

    [Fact]
    public void StackedText_DatedYear_IsOneDigitPerLine()
    {
        var spine = YearSpineCell.Create(1968, 750, 160);

        Assert.Equal("1\n9\n6\n8", spine.StackedText);
        Assert.Equal("1968", spine.YearText);
    }

    [Fact]
    public void StackedText_Undated_IsTwoLines()
    {
        var spine = YearSpineCell.Create(null, 3, 160);

        Assert.Equal("s.\nf.", spine.StackedText);
        Assert.Equal("Sin fecha", spine.YearText);
        Assert.True(spine.IsUndated);
    }

    [Fact]
    public void IsOnSpine_ElementInsideASpineCell_IsTrue()
    {
        bool inside = false;
        bool outside = true;
        StaPump.Run(_ =>
        {
            var leaf = new Border();
            var spineHost = new Border { DataContext = YearSpineCell.Create(1989, 5, 160), Child = leaf };
            var other = new Border { DataContext = "otra cosa" };
            inside = PhotoWorkspace.IsOnSpine(leaf);
            outside = PhotoWorkspace.IsOnSpine(other);
            GC.KeepAlive(spineHost);
        }, TimeSpan.FromSeconds(10));

        Assert.True(inside);
        Assert.False(outside);
    }

    [Theory]
    [InlineData(0, 0, false, true)]
    [InlineData(3, 40, false, true)]
    [InlineData(0, 0, true, false)]
    [InlineData(3, 40, true, false)]
    [InlineData(100, 80, false, false)]
    [InlineData(100, 80, true, false)]
    public void ShouldClearSelection_OnlyForAPlainClickOutsideASpine(
        double width, double height, bool startedOnSpine, bool expected)
    {
        Assert.Equal(expected, PhotoWorkspace.ShouldClearSelection(new Rect(10, 10, width, height), startedOnSpine));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(3, 40, true)]
    [InlineData(40, 3, true)]
    [InlineData(4, 4, false)]
    [InlineData(100, 80, false)]
    public void IsPlainClick_OnlyBelowFourPixelsOnAnyAxis(double width, double height, bool expected)
    {
        Assert.Equal(expected, PhotoWorkspace.IsPlainClick(new Rect(10, 10, width, height)));
    }
}
