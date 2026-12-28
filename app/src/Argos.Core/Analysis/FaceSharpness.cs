using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Core.Analysis;

/// <summary>
/// Mide la nitidez de un recorte de cara: decodifica el JPEG, lo pasa a gris,
/// toma el 60 % central y devuelve la varianza del laplaciano 3×3. Un valor bajo
/// indica una cara borrosa.
/// </summary>
public static class FaceSharpness
{
    private const double CentralFraction = 0.6;

    /// <summary>
    /// Varianza del laplaciano del 60 % central del recorte. Lanza si el recorte no es
    /// un JPEG decodificable.
    /// </summary>
    public static double Measure(byte[] jpeg)
    {
        if (jpeg is null)
            throw new ArgumentNullException(nameof(jpeg));
        if (jpeg.Length == 0)
            throw new ArgumentException("El recorte está vacío; no hay nada que medir.", nameof(jpeg));

        BitmapSource gray = DecodeGray(jpeg);
        int width = gray.PixelWidth;
        int height = gray.PixelHeight;
        if (width < 3 || height < 3)
            return 0;

        int centerWidth = Math.Max(1, (int)Math.Round(width * CentralFraction));
        int centerHeight = Math.Max(1, (int)Math.Round(height * CentralFraction));
        int offsetX = (width - centerWidth) / 2;
        int offsetY = (height - centerHeight) / 2;

        int stride = width;
        var pixels = new byte[stride * height];
        gray.CopyPixels(pixels, stride, 0);

        double sum = 0;
        double sumSquares = 0;
        int count = 0;
        for (int y = offsetY + 1; y < offsetY + centerHeight - 1; y++)
        {
            int row = y * stride;
            for (int x = offsetX + 1; x < offsetX + centerWidth - 1; x++)
            {
                int index = row + x;
                int laplacian = pixels[index - stride] + pixels[index + stride]
                    + pixels[index - 1] + pixels[index + 1] - 4 * pixels[index];
                sum += laplacian;
                sumSquares += (double)laplacian * laplacian;
                count++;
            }
        }

        if (count == 0)
            return 0;

        double mean = sum / count;
        return sumSquares / count - mean * mean;
    }

    private static BitmapSource DecodeGray(byte[] jpeg)
    {
        try
        {
            using var stream = new MemoryStream(jpeg, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            image.Freeze();

            BitmapSource gray = image.Format == PixelFormats.Gray8
                ? image
                : new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            gray.Freeze();
            return gray;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException)
        {
            throw new ArgumentException("El recorte no es un JPEG decodificable.", nameof(jpeg), ex);
        }
    }
}
