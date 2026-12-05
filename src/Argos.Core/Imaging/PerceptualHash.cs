using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Core.Imaging;

/// <summary>Huella perceptual dHash de 64 bits.</summary>
public static class PerceptualHash
{
    private const int GridWidth = 9;
    private const int GridHeight = 8;

    /// <summary>dHash de 64 bits sobre una rejilla de gris 9×8 (8 comparaciones por fila).</summary>
    public static long Compute(BitmapSource bmp)
    {
        if (bmp is null)
            throw new ArgumentNullException(nameof(bmp));
        if (bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0)
            throw new ArgumentException("La imagen no tiene píxeles.", nameof(bmp));

        var scaled = new TransformedBitmap(bmp,
            new ScaleTransform((double)GridWidth / bmp.PixelWidth, (double)GridHeight / bmp.PixelHeight));
        BitmapSource gray = scaled.Format == PixelFormats.Bgra32
            ? scaled
            : new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        gray.Freeze();

        int width = gray.PixelWidth;
        int height = gray.PixelHeight;
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        gray.CopyPixels(pixels, stride, 0);

        long hash = 0;
        int bit = 0;
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width - 1; x++)
            {
                if (Luma(pixels, row + x * 4) >= Luma(pixels, row + (x + 1) * 4))
                    hash |= 1L << bit;
                bit++;
            }
        }
        return hash;
    }

    /// <summary>Distancia de Hamming entre dos huellas.</summary>
    public static int Distance(long a, long b) => BitOperations.PopCount((ulong)(a ^ b));

    private static int Luma(byte[] pixels, int offset) =>
        (54 * pixels[offset + 2] + 183 * pixels[offset + 1] + 19 * pixels[offset] + 128) >> 8;
}
