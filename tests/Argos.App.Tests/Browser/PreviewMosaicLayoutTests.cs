using System.Windows;
using Argos.App.Browser;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Reparto del mosaico de la vista previa (docs/DISENO.md §8.2.5).</summary>
public class PreviewMosaicLayoutTests
{
    [Fact]
    public void Choose_SinglePhoto_IsOneByOne()
    {
        MosaicArrangement arrangement = MosaicLayout.Choose(1, 800, 600);
        Assert.Equal(1, arrangement.Columns);
        Assert.Equal(1, arrangement.Rows);
    }

    [Fact]
    public void Choose_TwoPhotosInTallPanel_IsOneColumnTwoRows()
    {
        // El ejemplo del diseño: 2 fotos en 1150×900 → 1 columna × 2 filas.
        MosaicArrangement arrangement = MosaicLayout.Choose(2, 1150, 900);
        Assert.Equal(1, arrangement.Columns);
        Assert.Equal(2, arrangement.Rows);
    }

    [Fact]
    public void Choose_FourPhotosInLandscape_IsTwoByTwo()
    {
        MosaicArrangement arrangement = MosaicLayout.Choose(4, 1150, 900);
        Assert.Equal(2, arrangement.Columns);
        Assert.Equal(2, arrangement.Rows);
    }

    [Fact]
    public void Choose_SixteenPhotosInLandscape_IsFourByFour()
    {
        MosaicArrangement arrangement = MosaicLayout.Choose(16, 1150, 900);
        Assert.Equal(4, arrangement.Columns);
        Assert.Equal(4, arrangement.Rows);
    }

    [Fact]
    public void Choose_OverTheCap_BehavesLikeTheCap()
    {
        MosaicArrangement arrangement = MosaicLayout.Choose(20, 1150, 900, max: MosaicLayout.DefaultMax);
        Assert.Equal(16, arrangement.Columns * arrangement.Rows);
    }

    [Fact]
    public void Choose_WithoutCanvas_IsEmpty()
    {
        Assert.True(MosaicLayout.Choose(4, 0, 0).IsEmpty);
        Assert.True(MosaicLayout.Choose(0, 800, 600).IsEmpty);
    }

    [Fact]
    public void CellBounds_DoNotOverlapAndFitTheCanvas()
    {
        const double width = 1000;
        const double height = 600;
        MosaicArrangement arrangement = MosaicLayout.Choose(4, width, height, gap: 4);

        var cells = new List<Rect>();
        for (int index = 0; index < 4; index++)
        {
            Rect cell = MosaicLayout.CellBounds(arrangement, index, width, height, gap: 4);
            Assert.True(cell.Width > 0);
            Assert.True(cell.Height > 0);
            Assert.True(cell.Right <= width + 0.001);
            Assert.True(cell.Bottom <= height + 0.001);
            cells.Add(cell);
        }

        for (int a = 0; a < cells.Count; a++)
            for (int b = a + 1; b < cells.Count; b++)
                Assert.False(cells[a].IntersectsWith(cells[b]), $"Las celdas {a} y {b} se solapan.");
    }
}
