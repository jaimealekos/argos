using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Imaging;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class ImageLoaderTests
{
    [Fact]
    public void LoadAppliesOrientationSix()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "o6.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 6, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0);

        Assert.Equal(300, loaded.PixelWidth);
        Assert.Equal(400, loaded.PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, loaded.Format);
        Assert.True(loaded.IsFrozen);

        // El degradado original es oscuro a la izquierda; tras girar 90° horario queda oscuro arriba.
        byte top = Pixel(loaded, 0, 0);
        byte bottom = Pixel(loaded, 0, loaded.PixelHeight - 1);
        Assert.True(top < bottom, "la orientación 6 debería girar la imagen 90° en sentido horario");
    }

    [Fact]
    public void LoadAppliesOrientationThree()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "o3.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 3, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0);

        // 180°: la esquina superior izquierda (oscura en el original) pasa a la inferior derecha.
        byte topLeft = Pixel(loaded, 0, 0);
        byte topRight = Pixel(loaded, loaded.PixelWidth - 1, 0);
        Assert.True(topLeft > topRight, "la orientación 3 debería girar la imagen 180°");
    }

    [Fact]
    public void LoadAppliesOrientationFive()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "o5.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 5, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0);

        Assert.Equal(300, loaded.PixelWidth);
        Assert.Equal(400, loaded.PixelHeight);
        // Transposición: el degradado horizontal original queda vertical, oscuro arriba.
        byte top = Pixel(loaded, 0, 0);
        byte bottom = Pixel(loaded, 0, loaded.PixelHeight - 1);
        Assert.True(top < bottom, "la orientación 5 debería transponer la imagen");
    }

    [Fact]
    public void LoadAppliesOrientationEight()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "o8.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 8, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0);

        Assert.Equal(300, loaded.PixelWidth);
        Assert.Equal(400, loaded.PixelHeight);
        // 90° antihorario: el lado oscuro original (izquierda) queda abajo.
        byte top = Pixel(loaded, 0, 0);
        byte bottom = Pixel(loaded, 0, loaded.PixelHeight - 1);
        Assert.True(top > bottom, "la orientación 8 debería girar la imagen 90° en sentido antihorario");
    }

    [Fact]
    public void LoadReducesLongSideKeepingAspect()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "grande.jpg");
        Synthetic.WriteJpeg(path, 4000, 3000, orientation: 1, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 100);

        Assert.Equal(100, loaded.PixelWidth);
        Assert.Equal(75, loaded.PixelHeight);
    }

    [Fact]
    public void LoadNeverUpscales()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "pequena.jpg");
        Synthetic.WriteJpeg(path, 40, 30, orientation: 1, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 512);

        Assert.Equal(40, loaded.PixelWidth);
        Assert.Equal(30, loaded.PixelHeight);
    }

    [Fact]
    public void LoadAppliesUserRotationAfterExif()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "rotada.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 1, taken: null);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0, userRotation: 90);

        Assert.Equal(300, loaded.PixelWidth);
        Assert.Equal(400, loaded.PixelHeight);
    }

    [Fact]
    public void LoadRejectsRenamedTextFile()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "falso.jpg");
        File.WriteAllText(path, "esto no es una imagen");

        Assert.Throws<NotSupportedImageException>(() => ImageLoader.Load(path, maxLongSide: 100));
    }

    private static byte Pixel(BitmapSource bitmap, int x, int y)
    {
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0]; // canal azul: el degradado es gris, sirve como luminancia
    }
}
