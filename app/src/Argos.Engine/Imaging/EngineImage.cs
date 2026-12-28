using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Engine.Imaging;

/// <summary>
/// Imagen en formato BGR de 24 bits por píxel, de tipo propio y simple.
/// </summary>
public sealed class Bgr24Image
{
    public int Width;
    public int Height;
    public int Stride;
    public byte[] Pixels;

    // Ruta de origen. Solo la usan los modelos falsos para derivar vectores
    // deterministas del nombre de fichero; los modelos reales la ignoran.
    internal string? Source;

    public Bgr24Image()
    {
        Pixels = [];
    }

    public Bgr24Image(int width, int height, byte[] pixels, int? stride = null)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        Stride = stride ?? width * 3;
    }
}

/// <summary>
/// Decodificación, orientación y recorte de imágenes con WIC (System.Windows.Media.Imaging).
/// </summary>
public static class EngineImage
{
    /// <summary>
    /// Decodifica un fichero de imagen, aplica la orientación EXIF (1–8) y reduce el lado
    /// largo a <paramref name="maxLongSide"/> píxeles (0 o negativo = sin límite).
    /// </summary>
    public static Bgr24Image Load(string path, int orientation, int maxLongSide)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No se pudo leer la imagen '{path}': el fichero no existe.");
        }

        try
        {
            var uri = new Uri(Path.GetFullPath(path));
            var source = Decode(uri, orientation, maxLongSide);
            return ToBgr24(source, path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"No se pudo leer la imagen '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Tamaño de la imagen ya orientada, sin decodificar los píxeles.
    /// </summary>
    public static (int Width, int Height) OrientedSize(string path, int orientation)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No se pudo leer la imagen '{path}': el fichero no existe.");
        }

        try
        {
            var (rawWidth, rawHeight) = ProbeSize(path);
            var swap = orientation is 5 or 6 or 7 or 8;
            return swap ? (rawHeight, rawWidth) : (rawWidth, rawHeight);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"No se pudo leer la imagen '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Rehace la decodificación a resolución completa (orientada) y recorta una región.
    /// Sirve para caras pequeñas en la imagen reducida. Devuelve el origen realmente recortado.
    /// </summary>
    public static Bgr24Image LoadRegion(string path, int orientation, int x, int y, int width, int height, out int actualX, out int actualY)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No se pudo leer la imagen '{path}': el fichero no existe.");
        }

        try
        {
            var uri = new Uri(Path.GetFullPath(path));
            var source = Decode(uri, orientation, maxLongSide: 0);
            actualX = Math.Clamp(x, 0, Math.Max(0, source.PixelWidth - 1));
            actualY = Math.Clamp(y, 0, Math.Max(0, source.PixelHeight - 1));
            var actualWidth = Math.Clamp(width, 1, source.PixelWidth - actualX);
            var actualHeight = Math.Clamp(height, 1, source.PixelHeight - actualY);
            var cropped = new CroppedBitmap(source, new Int32Rect(actualX, actualY, actualWidth, actualHeight));
            return ToBgr24(cropped, path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"No se pudo leer la imagen '{path}': {ex.Message}", ex);
        }
    }

    private static BitmapSource Decode(Uri uri, int orientation, int maxLongSide)
    {
        var (rawWidth, rawHeight) = ProbeSize(uri.LocalPath);

        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = uri;
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (maxLongSide > 0 && Math.Max(rawWidth, rawHeight) > maxLongSide)
        {
            if (rawWidth >= rawHeight)
            {
                image.DecodePixelWidth = maxLongSide;
            }
            else
            {
                image.DecodePixelHeight = maxLongSide;
            }
        }

        image.EndInit();
        return ApplyOrientation(image, orientation);
    }

    private static (int Width, int Height) ProbeSize(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private static Bgr24Image ToBgr24(BitmapSource source, string path)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        var stride = converted.PixelWidth * 3;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return new Bgr24Image(converted.PixelWidth, converted.PixelHeight, pixels, stride) { Source = path };
    }

    /// <summary>Recorta una región de la imagen. Las coordenadas fuera de límites se recortan con clamp.</summary>
    public static Bgr24Image Crop(Bgr24Image img, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("El recorte debe tener ancho y alto positivos.", nameof(width));
        }

        var pixels = new byte[width * height * 3];
        var sample = new byte[3];
        for (var yy = 0; yy < height; yy++)
        {
            for (var xx = 0; xx < width; xx++)
            {
                SampleBilinear(img, x + xx, y + yy, sample);
                var offset = (yy * width + xx) * 3;
                pixels[offset] = sample[0];
                pixels[offset + 1] = sample[1];
                pixels[offset + 2] = sample[2];
            }
        }

        return new Bgr24Image(width, height, pixels) { Source = img.Source };
    }

    /// <summary>Redimensiona la imagen por muestreo bilineal.</summary>
    public static Bgr24Image Resize(Bgr24Image img, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("El destino debe tener ancho y alto positivos.", nameof(width));
        }

        var pixels = new byte[width * height * 3];
        var sample = new byte[3];
        for (var y = 0; y < height; y++)
        {
            var sy = (y + 0.5) * img.Height / height - 0.5;
            for (var x = 0; x < width; x++)
            {
                var sx = (x + 0.5) * img.Width / width - 0.5;
                SampleBilinear(img, sx, sy, sample);
                var offset = (y * width + x) * 3;
                pixels[offset] = sample[0];
                pixels[offset + 1] = sample[1];
                pixels[offset + 2] = sample[2];
            }
        }

        return new Bgr24Image(width, height, pixels) { Source = img.Source };
    }

    /// <summary>
    /// Redimensiona con convolución cúbica (Catmull-Rom, a = -0.5) y antialias al reducir.
    /// Es el redimensionado de calidad que espera el preprocesado de M-CLIP.
    /// </summary>
    public static Bgr24Image ResizeHighQuality(Bgr24Image img, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("El destino debe tener ancho y alto positivos.", nameof(width));
        }

        var horizontal = ResampleHorizontal(img, width);
        return ResampleVertical(horizontal, height, img.Source);
    }

    private static Bgr24Image ResampleHorizontal(Bgr24Image img, int dstWidth)
    {
        var pixels = new byte[img.Height * dstWidth * 3];
        var scale = (double)dstWidth / img.Width;
        var support = scale < 1 ? 2.0 / scale : 2.0;
        var factor = Math.Min(scale, 1.0);
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < dstWidth; x++)
            {
                var center = (x + 0.5) / scale - 0.5;
                var left = (int)Math.Ceiling(center - support);
                var right = (int)Math.Floor(center + support);
                double sum = 0, a0 = 0, a1 = 0, a2 = 0;
                for (var i = left; i <= right; i++)
                {
                    var weight = Cubic((i - center) * factor);
                    if (weight == 0)
                    {
                        continue;
                    }

                    var xi = Math.Clamp(i, 0, img.Width - 1);
                    var source = y * img.Stride + xi * 3;
                    a0 += weight * img.Pixels[source];
                    a1 += weight * img.Pixels[source + 1];
                    a2 += weight * img.Pixels[source + 2];
                    sum += weight;
                }

                var offset = (y * dstWidth + x) * 3;
                if (sum != 0)
                {
                    pixels[offset] = ClampByte(a0 / sum);
                    pixels[offset + 1] = ClampByte(a1 / sum);
                    pixels[offset + 2] = ClampByte(a2 / sum);
                }
            }
        }

        return new Bgr24Image(dstWidth, img.Height, pixels) { Source = img.Source };
    }

    private static Bgr24Image ResampleVertical(Bgr24Image img, int dstHeight, string? source)
    {
        var pixels = new byte[dstHeight * img.Width * 3];
        var scale = (double)dstHeight / img.Height;
        var support = scale < 1 ? 2.0 / scale : 2.0;
        var factor = Math.Min(scale, 1.0);
        for (var y = 0; y < dstHeight; y++)
        {
            var center = (y + 0.5) / scale - 0.5;
            var top = (int)Math.Ceiling(center - support);
            var bottom = (int)Math.Floor(center + support);
            for (var x = 0; x < img.Width; x++)
            {
                double sum = 0, a0 = 0, a1 = 0, a2 = 0;
                for (var i = top; i <= bottom; i++)
                {
                    var weight = Cubic((i - center) * factor);
                    if (weight == 0)
                    {
                        continue;
                    }

                    var yi = Math.Clamp(i, 0, img.Height - 1);
                    var sourceOffset = yi * img.Stride + x * 3;
                    a0 += weight * img.Pixels[sourceOffset];
                    a1 += weight * img.Pixels[sourceOffset + 1];
                    a2 += weight * img.Pixels[sourceOffset + 2];
                    sum += weight;
                }

                var offset = (y * img.Width + x) * 3;
                if (sum != 0)
                {
                    pixels[offset] = ClampByte(a0 / sum);
                    pixels[offset + 1] = ClampByte(a1 / sum);
                    pixels[offset + 2] = ClampByte(a2 / sum);
                }
            }
        }

        return new Bgr24Image(img.Width, dstHeight, pixels) { Source = source };
    }

    private static double Cubic(double x)
    {
        const double a = -0.5;
        x = Math.Abs(x);
        if (x <= 1)
        {
            return ((a + 2) * x - (a + 3)) * x * x + 1;
        }

        if (x < 2)
        {
            return a * (x * x * x - 5 * x * x + 8 * x - 4);
        }

        return 0;
    }

    private static byte ClampByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    /// <summary>
    /// Recorte cuadrado 192×192 centrado en la caja con margen del 40 %, codificado en JPEG
    /// con calidad 85. Es el recorte que publica la operación <c>faces</c>.
    /// </summary>
    public static byte[] CropFaceJpeg(Bgr24Image img, double x1, double y1, double x2, double y2)
    {
        const int outSize = 192;
        var w = x2 - x1;
        var h = y2 - y1;
        var side = Math.Max(1.0, 1.4 * Math.Max(w, h));
        var cx = (x1 + x2) / 2.0;
        var cy = (y1 + y2) / 2.0;
        var left = cx - side / 2.0;
        var top = cy - side / 2.0;

        var pixels = new byte[outSize * outSize * 3];
        var sample = new byte[3];
        for (var y = 0; y < outSize; y++)
        {
            var sy = top + (y + 0.5) * side / outSize;
            for (var x = 0; x < outSize; x++)
            {
                var sx = left + (x + 0.5) * side / outSize;
                SampleBilinear(img, sx, sy, sample);
                var offset = (y * outSize + x) * 3;
                pixels[offset] = sample[0];
                pixels[offset + 1] = sample[1];
                pixels[offset + 2] = sample[2];
            }
        }

        return EncodeJpeg(pixels, outSize, outSize);
    }

    /// <summary>Muestreo bilineal con clamp en los bordes. Devuelve los canales B, G y R.</summary>
    internal static void SampleBilinear(Bgr24Image img, double fx, double fy, Span<byte> bgr)
    {
        var x = Math.Clamp(fx, 0, img.Width - 1);
        var y = Math.Clamp(fy, 0, img.Height - 1);
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var x1 = Math.Min(x0 + 1, img.Width - 1);
        var y1 = Math.Min(y0 + 1, img.Height - 1);
        var dx = x - x0;
        var dy = y - y0;

        for (var c = 0; c < 3; c++)
        {
            var p00 = img.Pixels[y0 * img.Stride + x0 * 3 + c];
            var p10 = img.Pixels[y0 * img.Stride + x1 * 3 + c];
            var p01 = img.Pixels[y1 * img.Stride + x0 * 3 + c];
            var p11 = img.Pixels[y1 * img.Stride + x1 * 3 + c];
            var top = p00 + (p10 - p00) * dx;
            var bottom = p01 + (p11 - p01) * dx;
            bgr[c] = (byte)Math.Clamp(Math.Round(top + (bottom - top) * dy), 0, 255);
        }
    }

    private static BitmapSource ApplyOrientation(BitmapSource src, int orientation)
    {
        var w = src.PixelWidth;
        var h = src.PixelHeight;
        var matrix = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, w, 0),
            3 => new Matrix(-1, 0, 0, -1, w, h),
            4 => new Matrix(1, 0, 0, -1, 0, h),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, h, 0),
            7 => new Matrix(0, -1, -1, 0, h, w),
            8 => new Matrix(0, -1, 1, 0, 0, w),
            _ => Matrix.Identity,
        };

        return matrix.IsIdentity ? src : new TransformedBitmap(src, new MatrixTransform(matrix));
    }

    private static byte[] EncodeJpeg(byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>Operaciones vectoriales compartidas por los codificadores.</summary>
internal static class VectorMath
{
    /// <summary>Normaliza in-place a norma L2 unidad. Un vector nulo se deja como está.</summary>
    public static float[] NormalizeL2(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
        {
            sum += (double)value * value;
        }

        var norm = Math.Sqrt(sum);
        if (norm <= 1e-12)
        {
            return vector;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }

        return vector;
    }
}

