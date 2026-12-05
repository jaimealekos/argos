using Argos.Engine.Faces;
using Argos.Engine.Imaging;
using Xunit;

namespace Argos.Engine.Tests;

public class FaceAlignerTests
{
    private static readonly double[,] Template =
    {
        { 38.2946, 51.6963 },
        { 73.5318, 51.5014 },
        { 56.0252, 71.7366 },
        { 41.5493, 92.3655 },
        { 70.7299, 92.2041 },
    };

    [Fact]
    public void PuntosDeLaPlantillaDanIdentidad()
    {
        var transform = FaceAligner.ComputeTransform(Flatten(1, 0, 0));

        Assert.Equal(1.0, transform[0], 6);
        Assert.Equal(0.0, transform[1], 6);
        Assert.Equal(0.0, transform[2], 6);
        Assert.Equal(0.0, transform[3], 6);
        Assert.Equal(1.0, transform[4], 6);
        Assert.Equal(0.0, transform[5], 6);
    }

    [Fact]
    public void PlantillaEscaladaYDesplazadaDanEscalaMitadYTraslacionCorrecta()
    {
        var transform = FaceAligner.ComputeTransform(Flatten(2, 10, 20));

        Assert.Equal(0.5, transform[0], 6);
        Assert.Equal(0.0, transform[1], 6);
        Assert.Equal(-5.0, transform[2], 6);
        Assert.Equal(0.0, transform[3], 6);
        Assert.Equal(0.5, transform[4], 6);
        Assert.Equal(-10.0, transform[5], 6);
    }

    [Fact]
    public void PlantillaRotadaRecuperaLaRotacionContraria()
    {
        const double angle = Math.PI / 6; // 30 grados
        var transform = FaceAligner.ComputeTransform(Rotated(angle));

        var cosine = Math.Cos(angle);
        var sine = Math.Sin(angle);
        Assert.Equal(cosine, transform[0], 6);
        Assert.Equal(sine, transform[1], 6);
        Assert.Equal(-sine, transform[3], 6);
        Assert.Equal(cosine, transform[4], 6);
    }

    [Fact]
    public void AlignMuestreaLaImagenConLaTransformacionConocida()
    {
        // Puntos al doble de la plantilla: la transformación reduce a la mitad, así que
        // el píxel destino (x,y) muestrea el origen (2x,2y).
        var source = new Bgr24Image(224, 224, new byte[224 * 224 * 3]);
        SetPixel(source, 20, 20, 1, 2, 3);
        SetPixel(source, 60, 60, 4, 5, 6);

        var aligned = FaceAligner.Align(source, Flatten(2, 0, 0), 112);

        AssertPixel(aligned, 10, 10, 1, 2, 3);
        AssertPixel(aligned, 30, 30, 4, 5, 6);
    }

    private static void SetPixel(Bgr24Image image, int x, int y, byte b, byte g, byte r)
    {
        var offset = y * image.Stride + x * 3;
        image.Pixels[offset] = b;
        image.Pixels[offset + 1] = g;
        image.Pixels[offset + 2] = r;
    }

    private static void AssertPixel(Bgr24Image image, int x, int y, byte b, byte g, byte r)
    {
        var offset = y * image.Stride + x * 3;
        Assert.Equal(b, image.Pixels[offset]);
        Assert.Equal(g, image.Pixels[offset + 1]);
        Assert.Equal(r, image.Pixels[offset + 2]);
    }

    private static double[] Rotated(double angle)
    {
        var cosine = Math.Cos(angle);
        var sine = Math.Sin(angle);
        var points = new double[10];
        for (var i = 0; i < 5; i++)
        {
            points[i * 2] = cosine * Template[i, 0] - sine * Template[i, 1];
            points[i * 2 + 1] = sine * Template[i, 0] + cosine * Template[i, 1];
        }

        return points;
    }

    private static double[] Flatten(double scale, double shiftX, double shiftY)
    {
        var points = new double[10];
        for (var i = 0; i < 5; i++)
        {
            points[i * 2] = Template[i, 0] * scale + shiftX;
            points[i * 2 + 1] = Template[i, 1] * scale + shiftY;
        }

        return points;
    }
}
