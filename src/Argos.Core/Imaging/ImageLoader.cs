using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Model;

namespace Argos.Core.Imaging;

/// <summary>Decodifica imágenes reducidas, orientadas y listas para cruzar hilos.</summary>
public static class ImageLoader
{
    /// <summary>
    /// Decodifica reducida (lado largo ≤ <paramref name="maxLongSide"/>; 0 = completa),
    /// aplica la orientación EXIF y la rotación de usuario y devuelve Bgra32 congelado.
    /// </summary>
    public static BitmapSource Load(string path, int maxLongSide, int userRotation = 0)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));
        if (maxLongSide < 0)
            throw new ArgumentOutOfRangeException(nameof(maxLongSide), "El lado largo máximo no puede ser negativo.");

        if (MediaFormats.IsRaw(path))
            return LoadRaw(path, maxLongSide, userRotation);

        int sourceWidth;
        int sourceHeight;
        int orientation;
        // La sonda de cabeceras usa un flujo con DelayCreation; la decodificación reducida
        // abre otro FileStream para no reutilizar el que el decodificador pueda retener.
        using (FileStream probeStream = ImageProbe.OpenRead(path))
        {
            BitmapFrame frame = ImageProbe.ProbeFrame(probeStream, path);
            sourceWidth = frame.PixelWidth;
            sourceHeight = frame.PixelHeight;
            orientation = ImageProbe.QueryOrientation(frame.Metadata as BitmapMetadata);
        }

        using FileStream decodeStream = ImageProbe.OpenRead(path);
        BitmapSource decoded = DecodeReduced(decodeStream, sourceWidth, sourceHeight, maxLongSide);
        return Finish(decoded, orientation, userRotation);
    }

    private static BitmapSource LoadRaw(string path, int maxLongSide, int userRotation)
    {
        RawPreview.Preview? preview = RawPreview.TryExtract(path);
        if (preview is null)
            throw new NotSupportedImageException(path, "el RAW no contiene una previa JPEG legible");

        RawPreview.Preview p = preview.Value;
        using var stream = new MemoryStream(p.Jpeg, writable: false);
        BitmapSource decoded = DecodeReduced(stream, p.Width, p.Height, maxLongSide);
        return Finish(decoded, p.Orientation, userRotation);
    }

    /// <summary>Decodifica con reducción DCT en la propia decodificación (nunca amplía).</summary>
    private static BitmapSource DecodeReduced(Stream stream, int sourceWidth, int sourceHeight, int maxLongSide)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

        if (maxLongSide > 0 && Math.Max(sourceWidth, sourceHeight) > maxLongSide)
        {
            if (sourceWidth >= sourceHeight)
                image.DecodePixelWidth = maxLongSide;
            else
                image.DecodePixelHeight = maxLongSide;
        }

        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource Finish(BitmapSource decoded, int exifOrientation, int userRotation)
    {
        BitmapSource bgra = decoded.Format == PixelFormats.Bgra32
            ? decoded
            : new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);

        BitmapSource result = MapPixels(bgra, exifOrientation);
        result = MapPixels(result, RotationToOrientation(userRotation));
        result.Freeze();
        return result;
    }

    /// <summary>Equivalencias entre la rotación de usuario y las orientaciones EXIF puras.</summary>
    private static int RotationToOrientation(int userRotation)
    {
        int normalized = ((userRotation % 360) + 360) % 360;
        return normalized switch
        {
            0 => 1,
            90 => 6,
            180 => 3,
            270 => 8,
            _ => throw new ArgumentException(
                $"La rotación de usuario debe ser múltiplo de 90; se recibió {userRotation}.", nameof(userRotation)),
        };
    }

    /// <summary>
    /// Reasigna píxeles según una orientación EXIF. La orientación 1 (o fuera de rango) no copia nada.
    /// Mapeo: para cada píxel destino (x,y) se toma el origen (a·x + b·y + e, c·x + d·y + f).
    /// </summary>
    private static BitmapSource MapPixels(BitmapSource source, int orientation)
    {
        if (orientation is < 2 or > 8)
            return source;

        int width = source.PixelWidth;
        int height = source.PixelHeight;

        (int A, int B, int C, int D, int E, int F, int DestWidth, int DestHeight) map = orientation switch
        {
            2 => (-1, 0, 0, 1, width - 1, 0, width, height),
            3 => (-1, 0, 0, -1, width - 1, height - 1, width, height),
            4 => (1, 0, 0, -1, 0, height - 1, width, height),
            5 => (0, 1, 1, 0, 0, 0, height, width),
            6 => (0, 1, -1, 0, 0, height - 1, height, width),
            7 => (0, -1, -1, 0, width - 1, height - 1, height, width),
            _ => (0, -1, 1, 0, width - 1, 0, height, width), // orientación 8
        };

        int sourceStride = width * 4;
        byte[] sourcePixels = new byte[sourceStride * height];
        source.CopyPixels(sourcePixels, sourceStride, 0);

        int destStride = map.DestWidth * 4;
        byte[] destPixels = new byte[destStride * map.DestHeight];
        for (int y = 0; y < map.DestHeight; y++)
        {
            int destRow = y * destStride;
            for (int x = 0; x < map.DestWidth; x++)
            {
                int sourceX = map.A * x + map.B * y + map.E;
                int sourceY = map.C * x + map.D * y + map.F;
                int sourceOffset = sourceY * sourceStride + sourceX * 4;
                int destOffset = destRow + x * 4;
                destPixels[destOffset] = sourcePixels[sourceOffset];
                destPixels[destOffset + 1] = sourcePixels[sourceOffset + 1];
                destPixels[destOffset + 2] = sourcePixels[sourceOffset + 2];
                destPixels[destOffset + 3] = sourcePixels[sourceOffset + 3];
            }
        }

        double dpiX = source.DpiX > 0 ? source.DpiX : 96;
        double dpiY = source.DpiY > 0 ? source.DpiY : 96;
        BitmapSource result = BitmapSource.Create(map.DestWidth, map.DestHeight, dpiX, dpiY,
            PixelFormats.Bgra32, null, destPixels, destStride);
        result.Freeze();
        return result;
    }
}
