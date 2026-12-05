using Argos.Core.Geo;
using Xunit;

namespace Argos.Core.Tests.Geo;

/// <summary>Recoloreado de las teselas de detalle (tarea 73).</summary>
public class TileRecolorTests
{
    [Fact]
    public void NoneLeavesThePixelsUntouched()
    {
        byte[] pixels = [10, 20, 30, 255];

        TileRecolorizer.Apply(pixels, TileRecolor.None);

        Assert.Equal(new byte[] { 10, 20, 30, 255 }, pixels);
    }

    [Theory]
    [InlineData(TileRecolor.DarkCanvas, 237, 72)]
    [InlineData(TileRecolor.DarkCanvas, 255, 86)]
    [InlineData(TileRecolor.DarkCanvas, 93, 167)]
    [InlineData(TileRecolor.LightCanvas, 237, 232)]
    [InlineData(TileRecolor.LightCanvas, 93, 110)]
    [InlineData(TileRecolor.LightCanvas, 255, 247)]
    public void TheThemeCurveMapsBackgroundRoadsAndText(TileRecolor recolor, byte input, byte expected)
    {
        byte[] pixels = [input, input, input, 255];

        TileRecolorizer.Apply(pixels, recolor);

        Assert.Equal(expected, pixels[0]);
        Assert.Equal(expected, pixels[1]);
        Assert.Equal(expected, pixels[2]);
        Assert.Equal(255, pixels[3]);
    }

    [Fact]
    public void ColouredPixelsBecomeGreyAndKeepTheirAlpha()
    {
        byte[] pixels = [0, 0, 255, 128];

        TileRecolorizer.Apply(pixels, TileRecolor.DarkCanvas);

        Assert.Equal(pixels[0], pixels[1]);
        Assert.Equal(pixels[1], pixels[2]);
        Assert.Equal(128, pixels[3]);
    }

    [Fact]
    public void UnknownRecolorThrowsInsteadOfSilentlyGreying()
    {
        byte[] pixels = [10, 20, 30, 255];

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => TileRecolorizer.Apply(pixels, (TileRecolor)99));

        Assert.Equal("recolor", error.ParamName);
    }
}
