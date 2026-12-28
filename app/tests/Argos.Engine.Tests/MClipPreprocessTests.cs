using Argos.Engine.Clip;
using Argos.Engine.Imaging;
using Xunit;

namespace Argos.Engine.Tests;

public class MClipPreprocessTests
{
    [Fact]
    public void RecorteCentralYNormalizacionEnTresPixeles()
    {
        var image = new Bgr24Image(448, 224, new byte[448 * 224 * 3]);
        // Píxel original (112, 0): al recortar el centro pasa a (0, 0). Formato B, G, R.
        var offset = (0 * 448 + 112) * 3;
        image.Pixels[offset] = 10;
        image.Pixels[offset + 1] = 20;
        image.Pixels[offset + 2] = 30;

        float[] mean = [0.5f, 0.4f, 0.3f];
        float[] std = [0.2f, 0.25f, 0.1f];

        var data = MClipEmbedder.PreprocessImage(image, mean, std, 255f);

        const int plane = 224 * 224;
        Assert.Equal((30f / 255f - 0.5f) / 0.2f, data[0], 5);
        Assert.Equal((20f / 255f - 0.4f) / 0.25f, data[plane], 5);
        Assert.Equal((10f / 255f - 0.3f) / 0.1f, data[2 * plane], 5);

        // Otros dos píxeles del recorte se quedan a cero: (1, 0) y (223, 223).
        Assert.Equal((0f - 0.5f) / 0.2f, data[1], 5);
        Assert.Equal((0f - 0.5f) / 0.2f, data[plane - 1], 5);
    }
}
