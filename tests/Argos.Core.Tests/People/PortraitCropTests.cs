using System.IO;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.People;
using Argos.Core.Tests.Imaging;
using Xunit;

namespace Argos.Core.Tests.People;

/// <summary>
/// Geometría del encuadre del retrato de persona (tarea 101): proporción 3:4 de la tarjeta de
/// Personas, límites del zoom y del desplazamiento y encuadre inicial derivado de la cara.
/// </summary>
public class PortraitCropTests
{
    /// <summary>144 × 192: la proporción del retrato de Personas.</summary>
    private const double Aspect = 144.0 / 192.0;

    [Fact]
    public void FromFace_StartsFromTheEngineSquareExpandedToThePortraitAspect()
    {
        // Lo que se veía era el cuadrado 1,4 × 400 px del motor, con Uniform en el marco 3:4.
        var face = new NormRect(0.25, 0.20, 0.30, 0.40);

        CoverCrop crop = PortraitCrop.FromFace(face, 1000, 1000, Aspect);

        double side = PortraitCrop.FaceSquareMargin * 0.40;
        Assert.Equal(side, crop.Width, 9);
        Assert.Equal(side / Aspect, crop.Height, 9);
        Assert.Equal(face.X + face.W / 2, crop.X + crop.Width / 2, 9);
        Assert.Equal(face.Y + face.H / 2, crop.Y + crop.Height / 2, 9);
        Assert.True(PortraitCrop.MatchesAspect(crop, 1000, 1000, Aspect));
    }

    [Fact]
    public void FromFace_ExpandsTheEngineSquareToThePortraitAspectAroundItsCenter()
    {
        var face = new NormRect(0.40, 0.30, 0.20, 0.20);

        CoverCrop crop = PortraitCrop.FromFace(face, 1000, 1000, Aspect);

        double side = PortraitCrop.FaceSquareMargin * 0.20;
        Assert.Equal(side, crop.Width, 9);
        Assert.Equal(side / Aspect, crop.Height, 9);
        Assert.Equal(face.X + face.W / 2, crop.X + crop.Width / 2, 9);
        Assert.Equal(face.Y + face.H / 2, crop.Y + crop.Height / 2, 9);
        Assert.True(PortraitCrop.MatchesAspect(crop, 1000, 1000, Aspect));
    }

    [Fact]
    public void FromFace_StaysInsideThePhotoWhenTheFaceTouchesTheEdge()
    {
        var face = new NormRect(0.90, 0.90, 0.10, 0.10);

        CoverCrop crop = PortraitCrop.FromFace(face, 1000, 1000, Aspect);

        Assert.True(crop.IsValid);
        Assert.True(crop.X >= 0 && crop.Y >= 0);
        Assert.True(crop.X + crop.Width <= 1 + 1e-9);
        Assert.True(crop.Y + crop.Height <= 1 + 1e-9);
        Assert.True(PortraitCrop.MatchesAspect(crop, 1000, 1000, Aspect));
    }

    [Fact]
    public void FromFace_WithoutAValidFace_UsesTheLargestPortraitCropOfThePhoto()
    {
        CoverCrop crop = PortraitCrop.FromFace(new NormRect(0.5, 0.5, 0, 0), 1200, 900, Aspect);

        Assert.Equal(0.0, crop.Y, 9);
        Assert.Equal(1.0, crop.Height, 9);
        Assert.Equal(900 * Aspect / 1200, crop.Width, 9);
        Assert.Equal((1 - crop.Width) / 2, crop.X, 9);
    }

    [Theory]
    [InlineData(0, 100, 0.75)]
    [InlineData(100, 0, 0.75)]
    [InlineData(100, 100, 0)]
    [InlineData(100, 100, -1)]
    public void FromFace_RejectsInvalidDimensions(double photoWidth, double photoHeight, double aspect)
    {
        Assert.ThrowsAny<ArgumentException>(
            () => PortraitCrop.FromFace(new NormRect(0.1, 0.1, 0.2, 0.2), photoWidth, photoHeight, aspect));
    }

    [Theory]
    [InlineData(6, 300, 400)]
    [InlineData(8, 300, 400)]
    public void FromFace_UsesTheOrientedDimensionsOfRotatedPhotos(int orientation, int expectedWidth,
        int expectedHeight)
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, $"orientacion-{orientation}.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation, taken: null);

        ImageInfo info = ImageProbe.Read(path);
        CoverCrop crop = PortraitCrop.FromFace(new NormRect(0.4, 0.4, 0.2, 0.2), info.Width, info.Height, Aspect);

        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedHeight, info.Height);
        Assert.True(crop.IsValid);
        Assert.True(PortraitCrop.MatchesAspect(crop, info.Width, info.Height, Aspect));
    }

    [Theory]
    [InlineData(4000, 3000)]
    [InlineData(3000, 4000)]
    public void Viewport_ForThePortraitFrame_CoversItAndLimitsZoomAndOffset(double photoWidth, double photoHeight)
    {
        var viewport = new CoverViewport(photoWidth, photoHeight, 144, 192);

        Assert.True(photoWidth * viewport.MinScale >= 144);
        Assert.True(photoHeight * viewport.MinScale >= 192);
        Assert.Equal(viewport.MinScale, viewport.ClampScale(0));
        Assert.Equal(viewport.MinScale * CoverViewport.MaxZoom, viewport.ClampScale(double.MaxValue));
        Assert.Equal(viewport.MinScale, viewport.MaxScale / CoverViewport.MaxZoom, 9);

        (double x, double y) = viewport.ClampOffset(100_000, 100_000, viewport.MaxScale);
        Assert.Equal(0, x, 9);
        Assert.Equal(0, y, 9);
        (x, y) = viewport.ClampOffset(-100_000, -100_000, viewport.MaxScale);
        Assert.Equal(144 - photoWidth * viewport.MaxScale, x, 6);
        Assert.Equal(192 - photoHeight * viewport.MaxScale, y, 6);
    }

    [Theory]
    [InlineData(4000, 3000)]
    [InlineData(3000, 4000)]
    public void FromFaceCrop_RoundTripsThroughTheViewport(double photoWidth, double photoHeight)
    {
        var viewport = new CoverViewport(photoWidth, photoHeight, 144, 192);
        CoverCrop initial = PortraitCrop.FromFace(new NormRect(0.4, 0.35, 0.2, 0.2),
            photoWidth, photoHeight, Aspect);

        (double scale, double offsetX, double offsetY) = viewport.FromCrop(initial);
        CoverCrop roundTrip = viewport.ToCrop(offsetX * 1.5, offsetY * 1.5, scale);

        Assert.True(roundTrip.IsValid);
        Assert.True(PortraitCrop.MatchesAspect(roundTrip, photoWidth, photoHeight, Aspect));
    }
}
