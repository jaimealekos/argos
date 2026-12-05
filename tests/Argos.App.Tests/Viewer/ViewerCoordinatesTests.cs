using Argos.App.Viewer;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Viewer;

public class ViewerCoordinatesTests
{
    [Theory]
    [InlineData(0, 0.1, 0.2, 0.3, 0.4)]
    [InlineData(90, 0.4, 0.1, 0.4, 0.3)]
    [InlineData(180, 0.6, 0.4, 0.3, 0.4)]
    [InlineData(270, 0.2, 0.6, 0.4, 0.3)]
    public void ForDisplay_RotatesTheStoredRect(int rotation, double x, double y, double w, double h)
    {
        NormRect displayed = FaceRotation.ForDisplay(new NormRect(0.1, 0.2, 0.3, 0.4), rotation);

        Assert.Equal(x, displayed.X, 9);
        Assert.Equal(y, displayed.Y, 9);
        Assert.Equal(w, displayed.W, 9);
        Assert.Equal(h, displayed.H, 9);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void RoundTrip_ReturnsTheOriginalRect(int rotation)
    {
        var original = new NormRect(0.1, 0.2, 0.3, 0.4);

        NormRect stored = FaceRotation.ForStorage(FaceRotation.ForDisplay(original, rotation), rotation);

        Assert.Equal(original.X, stored.X, 9);
        Assert.Equal(original.Y, stored.Y, 9);
        Assert.Equal(original.W, stored.W, 9);
        Assert.Equal(original.H, stored.H, 9);
    }

    [Fact]
    public void ForDisplay_WithInvalidRotation_Throws()
    {
        Assert.Throws<ArgumentException>(() => FaceRotation.ForDisplay(new NormRect(0, 0, 1, 1), 45));
    }
}
