using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Engine.Tests;

/// <summary>Utilidades comunes de las pruebas: imágenes sintéticas y localización de models/.</summary>
internal static class TestSupport
{
    /// <summary>Crea un JPEG de color uniforme y devuelve su ruta.</summary>
    public static string CreateJpeg(string path, int width, int height, byte b = 10, byte g = 20, byte r = 30)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 3] = b;
            pixels[i * 3 + 1] = g;
            pixels[i * 3 + 2] = r;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    /// <summary>Busca la carpeta <c>models/</c> subiendo desde el directorio de las pruebas.</summary>
    public static string? FindModelsDir()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "models");
            if (File.Exists(Path.Combine(candidate, "active.json")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
