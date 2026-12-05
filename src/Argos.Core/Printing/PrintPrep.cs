using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Core.Printing;

/// <summary>Uno de los seis papeles de Preparar e imprimir, en centímetros.</summary>
public sealed record PrintSize(double WidthCm, double HeightCm, string Name)
{
    /// <summary>True si el papel es apaisado.</summary>
    public bool Landscape => WidthCm >= HeightCm;

    /// <summary>Ancho entre alto; el marco se ajusta exactamente a esta proporción.</summary>
    public double Aspect => WidthCm / HeightCm;
}

/// <summary>Lo que sale del asistente: el papel, ya con su número final de píxeles.</summary>
public sealed record PreparedPrint(BitmapSource Sheet, PrintSize Size, int Dpi, int FrameW, int FrameH)
{
    /// <summary>Factor de remuestreo del marco al papel; por encima de 1 hay ampliación.</summary>
    public double Enlargement => FrameW <= 0 ? 1.0 : (double)Sheet.PixelWidth / FrameW;
}

/// <summary>Orientación como el grupo diédrico D4, en ocho estados.</summary>
public readonly record struct Orient(int Rot, bool Mirror)
{
    /// <summary>Sin giro ni espejo.</summary>
    public static readonly Orient Identity = new(0, false);

    /// <summary>True cuando el giro intercambia ancho y alto.</summary>
    public bool Swaps => (Rot % 180) != 0;

    /// <summary>Valor EXIF de la etiqueta 0x0112 para este estado.</summary>
    public int ToExif() => (Rot, Mirror) switch
    {
        (0, false) => 1,
        (0, true) => 2,
        (180, false) => 3,
        (180, true) => 4,
        (270, true) => 5,
        (90, false) => 6,
        (90, true) => 7,
        (270, false) => 8,
        _ => 1,
    };

    /// <summary>Construye la orientación desde el valor EXIF (1..8).</summary>
    public static Orient FromExif(int value) => value switch
    {
        2 => new Orient(0, true),
        3 => new Orient(180, false),
        4 => new Orient(180, true),
        5 => new Orient(270, true),
        6 => new Orient(90, false),
        7 => new Orient(90, true),
        8 => new Orient(270, false),
        _ => Identity,
    };
}

/// <summary>
/// La aritmética de imagen de Preparar e imprimir. Solo PresentationCore: la interfaz vive en
/// <c>Argos.App.Printing</c>.
/// </summary>
public static class PrintPrep
{
    /// <summary>Resolución mínima aceptada.</summary>
    public const int MinDpi = 72;

    /// <summary>Resolución máxima aceptada.</summary>
    public const int MaxDpi = 600;

    /// <summary>Resolución por defecto.</summary>
    public const int DefaultDpi = 300;

    private const double CmPerInch = 2.54;

    /// <summary>
    /// Primero los papeles apaisados y después los verticales, en orden fijo. El diálogo
    /// preselecciona uno y tiñe los tres que coinciden con la orientación de la foto.
    /// </summary>
    public static readonly PrintSize[] Sizes =
    [
        new(15.0, 10.0, "15 × 10 cm"),
        new(18.0, 13.0, "18 × 13 cm"),
        new(29.7, 21.0, "29.7 × 21 cm (A4)"),
        new(10.0, 15.0, "10 × 15 cm"),
        new(13.0, 18.0, "13 × 18 cm"),
        new(21.0, 29.7, "21 × 29.7 cm (A4)"),
    ];

    /// <summary>15 × 10 para una foto apaisada y 10 × 15 para una vertical; la cuadrada cuenta como apaisada.</summary>
    public static int DefaultIndex(bool photoIsLandscape) => photoIsLandscape ? 0 : 3;

    /// <summary>
    /// Tolerancia de proporción para considerar que la foto ya tiene la forma del papel: medio por
    /// ciento. Por dentro se recorta igualmente a la proporción exacta, pero no se avisa.
    /// </summary>
    public const double AspectTolerance = 0.005;

    /// <summary>Comprueba si una imagen ya tiene la proporción del papel dentro de la tolerancia.</summary>
    public static bool AspectMatches(double imgW, double imgH, double aspect)
        => imgH > 0 && Math.Abs(imgW / imgH - aspect) <= aspect * AspectTolerance;

    /// <summary>Número de píxeles de un papel a una resolución dada.</summary>
    public static (int W, int H) PixelsFor(PrintSize size, int dpi)
        => (Math.Max(1, (int)Math.Round(size.WidthCm / CmPerInch * dpi)),
            Math.Max(1, (int)Math.Round(size.HeightCm / CmPerInch * dpi)));

    /// <summary>El mayor rectángulo con la proporción dada que cabe dentro de una imagen.</summary>
    public static (double W, double H) MaxCrop(double imgW, double imgH, double aspect)
        => imgW / imgH > aspect ? (imgH * aspect, imgH) : (imgW, imgW / aspect);

    /// <summary>Resolución a la que imprimiría un marco de estos píxeles sin remuestrear.</summary>
    public static double NativeDpi(double framePixels, double edgeCm)
        => edgeCm <= 0 ? 0 : framePixels / (edgeCm / CmPerInch);

    /// <summary>Incrusta la orientación en los píxeles, con la misma matriz que usa el guardado.</summary>
    public static BitmapSource Oriented(BitmapSource src, Orient o)
    {
        if (o == Orient.Identity)
            return src;

        var matrix = new MatrixTransform(OrientMatrix(o));
        matrix.Freeze();
        var bitmap = new TransformedBitmap(src, matrix);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Marco redondeado a píxeles enteros y ajustado dentro de la imagen (lado mínimo 1).</summary>
    public static Int32Rect ClampFrame(Rect frame, int imgW, int imgH)
    {
        int x = Math.Clamp((int)Math.Round(frame.X), 0, Math.Max(0, imgW - 1));
        int y = Math.Clamp((int)Math.Round(frame.Y), 0, Math.Max(0, imgH - 1));
        int w = Math.Clamp((int)Math.Round(frame.Width), 1, Math.Max(1, imgW - x));
        int h = Math.Clamp((int)Math.Round(frame.Height), 1, Math.Max(1, imgH - y));
        return new Int32Rect(x, y, w, h);
    }

    /// <summary>Lleva un rectángulo de un espacio de píxeles a otro: primero proporción, luego límites.</summary>
    public static Int32Rect ScaleRect(Int32Rect r, int fromW, int fromH, int toW, int toH)
    {
        if (fromW <= 0 || fromH <= 0 || toW <= 0 || toH <= 0)
            return r;
        if (fromW == toW && fromH == toH)
            return r;

        double sx = (double)toW / fromW, sy = (double)toH / fromH;
        int x = Math.Clamp((int)Math.Round(r.X * sx), 0, toW - 1);
        int y = Math.Clamp((int)Math.Round(r.Y * sy), 0, toH - 1);
        int w = Math.Clamp((int)Math.Round(r.Width * sx), 1, toW - x);
        int h = Math.Clamp((int)Math.Round(r.Height * sy), 1, toH - y);
        return new Int32Rect(x, y, w, h);
    }

    /// <summary>
    /// Convierte la foto a resolución completa en el papel pedido: orientación incrustada, marco
    /// recortado, remuestreo al número de píxeles del papel y sello de resolución en la cabecera.
    /// <paramref name="frame"/> está en píxeles de la foto ya orientada.
    /// </summary>
    public static PreparedPrint Prepare(BitmapSource master, Orient orient, Int32Rect frame,
                                        PrintSize size, int dpi, double angle)
    {
        BitmapSource src = Oriented(master, orient);

        int fx = Math.Clamp(frame.X, 0, Math.Max(0, src.PixelWidth - 1));
        int fy = Math.Clamp(frame.Y, 0, Math.Max(0, src.PixelHeight - 1));
        int fw = Math.Clamp(frame.Width, 1, src.PixelWidth - fx);
        int fh = Math.Clamp(frame.Height, 1, src.PixelHeight - fy);

        if (angle != 0)
        {
            src = RotatedCrop(src, new Rect(fx, fy, fw, fh), angle);
        }
        else if (fx != 0 || fy != 0 || fw != src.PixelWidth || fh != src.PixelHeight)
        {
            var cropped = new CroppedBitmap(src, new Int32Rect(fx, fy, fw, fh));
            cropped.Freeze();
            src = cropped;
        }

        (int w, int h) = PixelsFor(size, dpi);
        if (src.PixelWidth != w || src.PixelHeight != h)
            src = Resample(src, w, h);

        return new PreparedPrint(Stamp(src, dpi), size, dpi, fw, fh);
    }

    /// <summary>
    /// El marco enderezado fuera de la foto. <paramref name="frame"/> es el recorte sin girar en
    /// píxeles orientados y <paramref name="angle"/> el giro horario aplicado. Solo se copia el
    /// rectángulo envolvente del marco; el muestreo bilineal es manual porque WPF no recorta girado.
    /// Entra y sale Bgra32.
    /// </summary>
    public static BitmapSource RotatedCrop(BitmapSource oriented, Rect frame, double angle)
    {
        int fw = Math.Max(1, (int)Math.Round(frame.Width));
        int fh = Math.Max(1, (int)Math.Round(frame.Height));
        double rad = angle * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double midX = frame.X + frame.Width / 2.0;
        double midY = frame.Y + frame.Height / 2.0;

        double ex = (frame.Width * Math.Abs(cos) + frame.Height * Math.Abs(sin)) / 2.0;
        double ey = (frame.Width * Math.Abs(sin) + frame.Height * Math.Abs(cos)) / 2.0;
        int bx = Math.Clamp((int)Math.Floor(midX - ex) - 1, 0, oriented.PixelWidth - 1);
        int by = Math.Clamp((int)Math.Floor(midY - ey) - 1, 0, oriented.PixelHeight - 1);
        int bx2 = Math.Clamp((int)Math.Ceiling(midX + ex) + 1, bx, oriented.PixelWidth - 1);
        int by2 = Math.Clamp((int)Math.Ceiling(midY + ey) + 1, by, oriented.PixelHeight - 1);
        int bw = bx2 - bx + 1, bh = by2 - by + 1;

        BitmapSource source = oriented.Format == PixelFormats.Bgra32
            ? oriented
            : new FormatConvertedBitmap(oriented, PixelFormats.Bgra32, null, 0.0);

        int stride = bw * 4;
        byte[] pixels = new byte[(long)stride * bh];
        source.CopyPixels(new Int32Rect(bx, by, bw, bh), pixels, stride, 0);

        byte[] output = new byte[(long)fw * fh * 4];
        for (int j = 0; j < fh; j++)
        {
            for (int i = 0; i < fw; i++)
            {
                double lu = i + 0.5 - fw / 2.0, lv = j + 0.5 - fh / 2.0;
                double px = midX + lu * cos - lv * sin - bx;
                double py = midY + lu * sin + lv * cos - by;

                int x0 = (int)Math.Floor(px - 0.5), y0 = (int)Math.Floor(py - 0.5);
                double fx2 = px - 0.5 - x0, fy2 = py - 0.5 - y0;
                int x1 = Math.Clamp(x0 + 1, 0, bw - 1), y1 = Math.Clamp(y0 + 1, 0, bh - 1);
                x0 = Math.Clamp(x0, 0, bw - 1);
                y0 = Math.Clamp(y0, 0, bh - 1);

                int o = ((j * fw) + i) * 4;
                for (int k = 0; k < 4; k++)
                {
                    double top = pixels[(y0 * bw + x0) * 4 + k] * (1 - fx2) +
                                 pixels[(y0 * bw + x1) * 4 + k] * fx2;
                    double bottom = pixels[(y1 * bw + x0) * 4 + k] * (1 - fx2) +
                                    pixels[(y1 * bw + x1) * 4 + k] * fx2;
                    output[o + k] = (byte)Math.Clamp(Math.Round(top * (1 - fy2) + bottom * fy2), 0, 255);
                }
            }
        }

        var bitmap = BitmapSource.Create(fw, fh, oriented.DpiX, oriented.DpiY,
                                         PixelFormats.Bgra32, null, output, fw * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Remuestrea una imagen al tamaño pedido con la misma ruta que el guardado.</summary>
    public static BitmapSource Resample(BitmapSource master, int targetPixelW, int targetPixelH)
    {
        double sx = (double)targetPixelW / master.PixelWidth;
        double sy = (double)targetPixelH / master.PixelHeight;
        var scale = new ScaleTransform(sx, sy);
        scale.Freeze();
        var transformed = new TransformedBitmap(master, scale);
        var cached = new CachedBitmap(transformed, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        cached.Freeze();
        return cached;
    }

    private static BitmapSource Stamp(BitmapSource src, int dpi)
    {
        if (Math.Abs(src.DpiX - dpi) < 0.01 && Math.Abs(src.DpiY - dpi) < 0.01 && src.IsFrozen)
            return src;

        int w = src.PixelWidth, h = src.PixelHeight;
        int stride = (w * src.Format.BitsPerPixel + 7) / 8;
        var px = new byte[(long)stride * h];
        src.CopyPixels(px, stride, 0);

        var bitmap = BitmapSource.Create(w, h, dpi, dpi, src.Format, src.Palette, px, stride);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Matriz WPF de cada orientación EXIF (convención de filas, y hacia abajo).</summary>
    public static Matrix OrientMatrix(Orient o) => o.ToExif() switch
    {
        1 => new Matrix(1, 0, 0, 1, 0, 0),
        2 => new Matrix(-1, 0, 0, 1, 0, 0),
        3 => new Matrix(-1, 0, 0, -1, 0, 0),
        4 => new Matrix(1, 0, 0, -1, 0, 0),
        5 => new Matrix(0, 1, 1, 0, 0, 0),
        6 => new Matrix(0, 1, -1, 0, 0, 0),
        7 => new Matrix(0, -1, -1, 0, 0, 0),
        8 => new Matrix(0, -1, 1, 0, 0, 0),
        _ => Matrix.Identity,
    };
}
