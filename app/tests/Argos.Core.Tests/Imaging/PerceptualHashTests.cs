using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Imaging;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class PerceptualHashTests
{
    [Fact]
    public void DistanceIsSmallForRescaledImage()
    {
        BitmapSource original = Synthetic.Gradient(200, 200, horizontal: true);
        var rescaled = new TransformedBitmap(original, new ScaleTransform(0.25, 0.25));
        rescaled.Freeze();

        long a = PerceptualHash.Compute(original);
        long b = PerceptualHash.Compute(rescaled);

        Assert.True(PerceptualHash.Distance(a, b) <= 4,
            $"una imagen reescalada no debería cambiar la huella (distancia {PerceptualHash.Distance(a, b)})");
    }

    [Fact]
    public void DistanceIsLargeForDifferentImages()
    {
        BitmapSource horizontal = Synthetic.Gradient(120, 120, horizontal: true);
        BitmapSource vertical = Synthetic.Gradient(120, 120, horizontal: false);

        int distance = PerceptualHash.Distance(PerceptualHash.Compute(horizontal), PerceptualHash.Compute(vertical));

        Assert.True(distance >= 20, $"un degradado horizontal y uno vertical deberían diferir (distancia {distance})");
    }

    [Fact]
    public void DistanceOfIdenticalHashIsZero()
    {
        Assert.Equal(0, PerceptualHash.Distance(123456789L, 123456789L));
    }
}
