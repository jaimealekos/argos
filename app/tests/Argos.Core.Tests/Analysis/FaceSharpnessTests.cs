using Argos.Core.Analysis;
using Xunit;

namespace Argos.Core.Tests.Analysis;

public class FaceSharpnessTests
{
    [Fact]
    public void SharpCropExceedsDefaultThresholdAndBlurredCropFallsBelow()
    {
        double threshold = new AnalysisOptions().MinSharpness;
        double sharp = FaceSharpness.Measure(SharpnessImages.SharpJpeg());
        double blurred = FaceSharpness.Measure(SharpnessImages.BlurredJpeg());

        Assert.True(sharp >= threshold, $"la nitidez del recorte nítido fue {sharp}, umbral {threshold}");
        Assert.True(blurred < threshold, $"la nitidez del recorte desenfocado fue {blurred}, umbral {threshold}");
        Assert.True(blurred < sharp, $"desenfocado {blurred}, nítido {sharp}");
    }

    [Fact]
    public void NullCropThrows() => Assert.Throws<ArgumentNullException>(() => FaceSharpness.Measure(null!));

    [Fact]
    public void EmptyCropThrows() => Assert.Throws<ArgumentException>(() => FaceSharpness.Measure(Array.Empty<byte>()));
}
