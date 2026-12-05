using Argos.App.Browser;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Texto y medidas del lomo de mes (docs/DISENO.md §15.7): la mitad de ancho que el de año, letra
/// más pequeña y el mes con el año en la etiqueta.
/// </summary>
public class MonthSpineCellTests
{
    [Theory]
    [InlineData(96, 14, 9, 80)]
    [InlineData(128, 16, 10, 112)]
    [InlineData(160, 18, 11, 144)]
    [InlineData(200, 20, 12, 184)]
    [InlineData(256, 22, 13, 240)]
    [InlineData(320, 24, 14, 304)]
    public void Create_UsesTheThinMonthMetricsOfTheStep(
        double cellSize, double width, double fontSize, double height)
    {
        MonthSpineCell spine = MonthSpineCell.Create(2025, 1, 12, cellSize);

        Assert.Equal(width, spine.SpineWidth);
        Assert.Equal(fontSize, spine.MonthFontSize);
        Assert.Equal(height, spine.SpineHeight);
    }

    [Fact]
    public void Create_WidthIsHalfTheYearSpineWidth()
    {
        foreach (double cellSize in GridSizes.Steps)
        {
            MonthSpineCell month = MonthSpineCell.Create(2025, 1, 1, cellSize);
            YearSpineCell year = YearSpineCell.Create(2025, 1, cellSize);

            Assert.Equal(year.SpineWidth / 2, month.SpineWidth);
            Assert.True(month.MonthFontSize < year.YearFontSize);
        }
    }

    [Fact]
    public void MonthText_IsMonthAndYearWithTwoAndFourDigits()
    {
        MonthSpineCell spine = MonthSpineCell.Create(2025, 1, 7, 96);

        Assert.Equal("01.2025", spine.MonthText);
        Assert.Equal("0\n1\n.\n2\n0\n2\n5", spine.StackedText);
        Assert.Equal("Mes 01.2025", spine.MonthAutomationName);
        Assert.Contains("7 fotos en esta vista", spine.MonthToolTip);
    }

    [Fact]
    public void ApplyCellSize_ZoomRecalculatesTheMeasures()
    {
        MonthSpineCell spine = MonthSpineCell.Create(2025, 1, 7, 96);

        spine.ApplyCellSize(320);

        Assert.Equal(24, spine.SpineWidth);
        Assert.Equal(14, spine.MonthFontSize);
        Assert.Equal(304, spine.SpineHeight);
        Assert.Equal(18, spine.LabelWidth);
    }
}
