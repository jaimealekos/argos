using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Printing;
using Xunit;

namespace Argos.Core.Tests.Printing;

/// <summary>Aritmética de Preparar e imprimir con bitmaps sintéticos, sin impresora.</summary>
public class PrintPrepTests
{
    [Fact]
    public void SheetSizesKeepTheDocumentedOrderAndAspect()
    {
        Assert.Equal(6, PrintPrep.Sizes.Length);
        Assert.Equal("15 × 10 cm", PrintPrep.Sizes[0].Name);
        Assert.True(PrintPrep.Sizes[0].Landscape);
        Assert.Equal(1.5, PrintPrep.Sizes[0].Aspect, 6);
        Assert.Equal("10 × 15 cm", PrintPrep.Sizes[3].Name);
        Assert.False(PrintPrep.Sizes[3].Landscape);
        Assert.Equal(0, PrintPrep.DefaultIndex(photoIsLandscape: true));
        Assert.Equal(3, PrintPrep.DefaultIndex(photoIsLandscape: false));
    }

    [Fact]
    public void PixelsForRoundsCentimetresAtTheRequestedResolution()
    {
        (int w, int h) = PrintPrep.PixelsFor(PrintPrep.Sizes[0], 300);
        Assert.Equal(1772, w);
        Assert.Equal(1181, h);

        (int minW, int minH) = PrintPrep.PixelsFor(new PrintSize(0.01, 0.01, "diminuto"), 72);
        Assert.Equal(1, minW);
        Assert.Equal(1, minH);
    }

    [Theory]
    [InlineData(3000, 2000, 1.5, true)]
    [InlineData(3000, 2010, 1.5, true)]
    [InlineData(3000, 2200, 1.5, false)]
    [InlineData(2000, 3000, 1.5, false)]
    public void AspectMatchesUsesHalfAPercentTolerance(int width, int height, double aspect, bool expected)
        => Assert.Equal(expected, PrintPrep.AspectMatches(width, height, aspect));

    [Fact]
    public void MaxCropTakesTheLargestRectangleOfTheRequestedShape()
    {
        (double w1, double h1) = PrintPrep.MaxCrop(300, 100, 1.5);
        Assert.Equal(150.0, w1, 6);
        Assert.Equal(100.0, h1, 6);

        (double w2, double h2) = PrintPrep.MaxCrop(300, 100, 0.5);
        Assert.Equal(50.0, w2, 6);
        Assert.Equal(100.0, h2, 6);

        (double w3, double h3) = PrintPrep.MaxCrop(100, 100, 1.0);
        Assert.Equal(100.0, w3, 6);
        Assert.Equal(100.0, h3, 6);
    }

    [Fact]
    public void ClampFrameRoundsAndKeepsTheFrameInsideTheImage()
    {
        Assert.Equal(new Int32Rect(0, 0, 10, 20), PrintPrep.ClampFrame(new Rect(-5, -6, 10, 20), 100, 100));
        Assert.Equal(new Int32Rect(90, 90, 10, 10), PrintPrep.ClampFrame(new Rect(90, 90, 30, 30), 100, 100));
        Assert.Equal(new Int32Rect(0, 0, 1, 1), PrintPrep.ClampFrame(new Rect(0, 0, 0, 0), 100, 100));
    }

    [Fact]
    public void ScaleRectKeepsProportionsAndBounds()
    {
        Assert.Equal(new Int32Rect(50, 25, 50, 25),
            PrintPrep.ScaleRect(new Int32Rect(100, 50, 100, 50), 200, 100, 100, 50));
        Assert.Equal(new Int32Rect(0, 0, 1, 1),
            PrintPrep.ScaleRect(new Int32Rect(0, 0, 0, 0), 100, 100, 50, 50));
    }

    [Fact]
    public void PrepareCropsResamplesAndStampsTheResolution()
    {
        BitmapSource master = Solid(100, 80);
        PreparedPrint prepared = PrintPrep.Prepare(master, Orient.Identity,
            new Int32Rect(10, 5, 60, 40), PrintPrep.Sizes[0], 300, angle: 0);

        Assert.Equal(1772, prepared.Sheet.PixelWidth);
        Assert.Equal(1181, prepared.Sheet.PixelHeight);
        Assert.Equal(300, prepared.Sheet.DpiX, 3);
        Assert.Equal(300, prepared.Sheet.DpiY, 3);
        Assert.Equal(60, prepared.FrameW);
        Assert.Equal(40, prepared.FrameH);
        Assert.True(prepared.Enlargement > 1);
    }

    [Fact]
    public void PrepareBakesTheOrientationBeforeCropping()
    {
        BitmapSource master = Solid(40, 20);
        PreparedPrint prepared = PrintPrep.Prepare(master, new Orient(90, false),
            new Int32Rect(0, 0, 20, 40), PrintPrep.Sizes[3], 150, angle: 0);

        Assert.Equal(591, prepared.Sheet.PixelWidth);
        Assert.Equal(886, prepared.Sheet.PixelHeight);
        Assert.Equal(20, prepared.FrameW);
        Assert.Equal(40, prepared.FrameH);
    }

    [Fact]
    public void RotatedCropProducesTheRequestedFrameOfBgra32()
    {
        BitmapSource source = Solid(100, 100, Colors.Red);
        BitmapSource result = PrintPrep.RotatedCrop(source, new Rect(30, 30, 40, 20), 45);

        Assert.Equal(40, result.PixelWidth);
        Assert.Equal(20, result.PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, result.Format);
        Assert.True(result.IsFrozen);
    }

    [Fact]
    public void OrientRoundTripsThroughExifValues()
    {
        for (int exif = 1; exif <= 8; exif++)
        {
            Orient orient = Orient.FromExif(exif);
            Assert.Equal(exif, orient.ToExif());
            Assert.Equal(exif != 1, orient != Orient.Identity);
        }
    }

    private static BitmapSource Solid(int width, int height, Color? color = null)
    {
        Color fill = color ?? Colors.SteelBlue;
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = fill.B;
            pixels[offset + 1] = fill.G;
            pixels[offset + 2] = fill.R;
            pixels[offset + 3] = fill.A;
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
