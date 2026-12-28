using System.Windows;
using Argos.App.Home;
using Argos.Core.Collections;
using Xunit;

namespace Argos.App.Tests.Base;

public class CoverCropFrameTests
{
    private static readonly Size CardFrame = new(320, 200);

    [Fact]
    public void EditorFrameSize_LimitsHeightOnTallWorkArea()
    {
        Size frame = HomeCover.EditorFrameSize(1.6, new Size(1920, 1040), CardFrame);

        Assert.Equal(998.4, frame.Width, 6);
        Assert.Equal(624, frame.Height, 6);
    }

    [Fact]
    public void EditorFrameSize_LimitsWidthOnWideWorkArea()
    {
        Size frame = HomeCover.EditorFrameSize(1.6, new Size(3000, 1000), CardFrame);

        Assert.Equal(960, frame.Width, 6);
        Assert.Equal(600, frame.Height, 6);
    }

    [Fact]
    public void EditorFrameSize_NeverShrinksBelowTheCardOnTinyScreens()
    {
        Size frame = HomeCover.EditorFrameSize(1.6, new Size(100, 100), CardFrame);

        Assert.True(frame.Width >= CardFrame.Width);
        Assert.True(frame.Height >= CardFrame.Height);
    }

    [Fact]
    public void EditorFrameSize_OnTinyScreenWithTallAspect_KeepsMinimumAndAspect()
    {
        const double aspect = 2.5;
        Size frame = HomeCover.EditorFrameSize(aspect, new Size(100, 100), CardFrame);

        Assert.True(frame.Width >= CardFrame.Width);
        Assert.True(frame.Height >= CardFrame.Height);
        Assert.Equal(aspect, frame.Width / frame.Height, 6);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void EditorFrameSize_InvalidAspect_ReturnsMinimum(double aspect)
    {
        Size frame = HomeCover.EditorFrameSize(aspect, new Size(1920, 1040), CardFrame);

        Assert.Equal(CardFrame, frame);
    }

    [Theory]
    [InlineData(1.6, 1920, 1040)]
    [InlineData(1.6, 3000, 1000)]
    [InlineData(1.6, 100, 100)]
    [InlineData(0.75, 1920, 1040)]
    [InlineData(2.5, 2560, 1440)]
    public void EditorFrameSize_KeepsTheRequestedAspect(double aspect, double width, double height)
    {
        Size frame = HomeCover.EditorFrameSize(aspect, new Size(width, height), CardFrame);

        Assert.Equal(aspect, frame.Width / frame.Height, 6);
    }

    [Fact]
    public void SavedCrop_ReopensWithTheSameFramingInTheBiggerViewport()
    {
        const double aspect = 1.6;
        Size smallFrame = HomeCover.EditorFrameSize(aspect, new Size(400, 300), CardFrame);
        Size bigFrame = HomeCover.EditorFrameSize(aspect, new Size(1920, 1040), CardFrame);

        var small = new CoverViewport(4000, 3000, smallFrame.Width, smallFrame.Height);
        CoverCrop saved = small.ToCrop(-40, -25, small.MinScale * 1.7);
        Assert.True(saved.IsValid);

        var big = new CoverViewport(4000, 3000, bigFrame.Width, bigFrame.Height);
        (double scale, double offsetX, double offsetY) = big.FromCrop(saved);
        CoverCrop reopened = big.ToCrop(offsetX, offsetY, scale);

        Assert.Equal(saved.X, reopened.X, 6);
        Assert.Equal(saved.Y, reopened.Y, 6);
        Assert.Equal(saved.Width, reopened.Width, 6);
        Assert.Equal(saved.Height, reopened.Height, 6);
    }
}
