using System;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class NormRectTests
{
    [Fact]
    public void AreaMultipliesSides()
    {
        Assert.Equal(0.06, new NormRect(0.1, 0.1, 0.3, 0.2).Area, 10);
    }

    [Fact]
    public void FromPixelsNormalizesAgainstImage()
    {
        Assert.Equal(new NormRect(0.1, 0.1, 0.3, 0.2), NormRect.FromPixels(10, 20, 30, 40, 100, 200));
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(100, 0)]
    [InlineData(-1, 200)]
    [InlineData(100, -1)]
    public void FromPixelsThrowsWhenImageSizeIsNotPositive(int imageWidth, int imageHeight)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => NormRect.FromPixels(0, 0, 10, 10, imageWidth, imageHeight));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void IoUOfEqualRectsIsOne()
    {
        var rect = new NormRect(0.2, 0.2, 0.4, 0.4);
        Assert.Equal(1.0, rect.IoU(rect), 10);
    }

    [Fact]
    public void IoUOfDisjointRectsIsZero()
    {
        var a = new NormRect(0, 0, 0.2, 0.2);
        var b = new NormRect(0.5, 0.5, 0.2, 0.2);
        Assert.Equal(0.0, a.IoU(b), 10);
    }

    [Fact]
    public void IoUIsZeroWhenUnionIsZero()
    {
        var empty = new NormRect(0, 0, 0, 0);
        Assert.Equal(0.0, empty.IoU(new NormRect(0, 0, 0, 0)), 10);
        Assert.Equal(0.0, new NormRect(0.9, 0.9, 0, 0).IoU(empty), 10);
    }

    [Fact]
    public void IoUWithContainmentIsAreaRatio()
    {
        var big = new NormRect(0, 0, 1, 1);
        var small = new NormRect(0, 0, 0.5, 0.5);
        Assert.Equal(0.25, big.IoU(small), 10);
    }

    [Fact]
    public void ClampRestrictsToValidRange()
    {
        var clamped = new NormRect(-0.2, 0.5, 1.5, -0.3).Clamp();
        Assert.Equal(new NormRect(0, 0.5, 1, 0), clamped);
    }

    [Theory]
    [InlineData(0.9, 0.0, 0.5, 0.5, 0.9, 0.0, 0.1, 0.5)]
    [InlineData(-0.2, 0.5, 1.5, 0.3, 0.0, 0.5, 1.0, 0.3)]
    public void ClampReconstructsSizeFromEdges(
        double x, double y, double w, double h,
        double expectedX, double expectedY, double expectedW, double expectedH)
    {
        var clamped = new NormRect(x, y, w, h).Clamp();
        Assert.Equal(expectedX, clamped.X, 10);
        Assert.Equal(expectedY, clamped.Y, 10);
        Assert.Equal(expectedW, clamped.W, 10);
        Assert.Equal(expectedH, clamped.H, 10);
    }
}
