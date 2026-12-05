using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.App.Printing;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 147: en el encuadre para imprimir el marco se gira arrastrando junto a sus esquinas. El
/// lienzo deja un borde alrededor de la foto para que las asas de giro se puedan agarrar aunque
/// el marco llegue al borde de la foto, que es como se abre por defecto.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class Tarea147FramingRotateTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea147FramingRotateTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(-30)]
    public void RotorsSitOutsideTheCornersAndInsideTheCanvas(double angle)
    {
        _host.Run(() =>
        {
            const double imgW = 3000, imgH = 2000, canvasW = 900, canvasH = 600;
            var pad = new FramePad(Solid(30, 20), imgW, imgH, editor: true);
            pad.Fit(canvasW, canvasH);

            Assert.Equal(FramePad.EditorMargin, pad.Margin);
            Assert.True(pad.OffX >= pad.Margin - 1 && pad.OffY >= pad.Margin - 1,
                "La foto debe dejar el borde reservado para girar.");

            // Marco a tamaño máximo, tocando los cuatro bordes de la foto.
            for (int i = 0; i < 4; i++)
            {
                Point corner = pad.Handle(i, 0, 0, imgW, imgH, angle);
                Point rotor = pad.Rotor(i, 0, 0, imgW, imgH, angle);
                double gap = Math.Sqrt(Math.Pow(rotor.X - corner.X, 2) + Math.Pow(rotor.Y - corner.Y, 2));
                Assert.Equal(FramePad.RotorOffset, gap, 6);

                if (angle == 0)
                {
                    Assert.InRange(rotor.X, 0, canvasW);
                    Assert.InRange(rotor.Y, 0, canvasH);
                    Point mid = pad.Handle(-1, 0, 0, imgW, imgH, 0);
                    Assert.True(Math.Abs(rotor.X - mid.X) > Math.Abs(corner.X - mid.X),
                        "El asa queda fuera del marco.");
                }
            }
        });
    }

    [Fact]
    public void PreviewPadHasNoMargin()
    {
        _host.Run(() =>
        {
            var pad = new FramePad(Solid(30, 20), 3000, 2000, editor: false);
            pad.Fit(300, 200);
            Assert.Equal(0, pad.Margin);
            Assert.Equal(0.1, pad.Scale, 6);
        });
    }

    [Fact]
    public void CapturesTheRotatedFrame()
    {
        _host.Run(() =>
        {
            const double imgW = 1500, imgH = 1000;
            var pad = new FramePad(Gradient(300, 200), imgW, imgH, editor: true);
            var host = new Border { Width = 760, Height = 520, Child = pad.Canvas };
            host.Measure(new Size(760, 520));
            host.Arrange(new Rect(0, 0, 760, 520));
            pad.Fit(pad.Canvas.ActualWidth, pad.Canvas.ActualHeight);
            pad.Draw(250, 180, 900, 600, 8);
            host.UpdateLayout();

            string path = Save(host, "tarea147-encuadre-girado.png");
            Assert.True(File.Exists(path));
        });
    }

    private static BitmapSource Solid(int width, int height) => Fill(width, height, (_, _) => (90, 120, 160));

    private static BitmapSource Gradient(int width, int height) =>
        Fill(width, height, (x, y) => ((byte)(60 + 150 * x / width), (byte)(80 + 120 * y / height), 140));

    private static BitmapSource Fill(int width, int height, Func<int, int, (int B, int G, int R)> color)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (int b, int g, int r) = color(x, y);
                int offset = y * stride + x * 4;
                pixels[offset] = (byte)b;
                pixels[offset + 1] = (byte)g;
                pixels[offset + 2] = (byte)r;
                pixels[offset + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Argos.App")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("No se encontró src/Argos.App subiendo desde " + AppContext.BaseDirectory);
    }
}
