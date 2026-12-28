using Argos.Engine.Imaging;
using Xunit;

namespace Argos.Engine.Tests;

public class EngineImageTests
{
    [Fact]
    public void ResizeHighQualityMantieneUnaImagenUniforme()
    {
        var image = new Bgr24Image(8, 8, new byte[8 * 8 * 3]);
        for (var i = 0; i < 8 * 8; i++)
        {
            image.Pixels[i * 3] = 10;
            image.Pixels[i * 3 + 1] = 20;
            image.Pixels[i * 3 + 2] = 30;
        }

        var resized = EngineImage.ResizeHighQuality(image, 3, 3);

        Assert.Equal(3, resized.Width);
        Assert.Equal(3, resized.Height);
        for (var i = 0; i < 3 * 3; i++)
        {
            Assert.Equal(10, resized.Pixels[i * 3]);
            Assert.Equal(20, resized.Pixels[i * 3 + 1]);
            Assert.Equal(30, resized.Pixels[i * 3 + 2]);
        }
    }

    [Fact]
    public void ResizeHighQualityAMismaEscalaConservaElPatron()
    {
        var image = new Bgr24Image(4, 4, new byte[4 * 4 * 3]);
        image.Pixels[(1 * 4 + 2) * 3] = 200;
        image.Pixels[(1 * 4 + 2) * 3 + 1] = 100;
        image.Pixels[(1 * 4 + 2) * 3 + 2] = 50;

        var resized = EngineImage.ResizeHighQuality(image, 4, 4);

        var offset = (1 * 4 + 2) * 3;
        Assert.Equal(200, resized.Pixels[offset]);
        Assert.Equal(100, resized.Pixels[offset + 1]);
        Assert.Equal(50, resized.Pixels[offset + 2]);
    }
}
