using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.Core.Tests.Imaging;

/// <summary>Genera imágenes sintéticas y directorios temporales para las pruebas de Imaging.</summary>
internal static class Synthetic
{
    /// <summary>Degradado en escala de grises, horizontal o vertical, en Bgra32 congelado.</summary>
    public static BitmapSource Gradient(int width, int height, bool horizontal)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "El degradado necesita píxeles.");

        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                byte value = (byte)(horizontal
                    ? x * 255 / Math.Max(1, width - 1)
                    : y * 255 / Math.Max(1, height - 1));
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Escribe un JPEG con orientación y fecha EXIF opcionales.</summary>
    public static void WriteJpeg(string path, int width, int height, int orientation, string? taken,
        bool dateTimeFallback = false) =>
        File.WriteAllBytes(path, EncodeJpeg(width, height, orientation, taken, dateTimeFallback));

    /// <summary>Codifica un JPEG en memoria con orientación y fecha EXIF opcionales.</summary>
    public static byte[] EncodeJpeg(int width, int height, int orientation, string? taken = null,
        bool dateTimeFallback = false)
    {
        BitmapSource bitmap = Gradient(width, height, horizontal: true);

        BitmapMetadata? metadata = null;
        if (orientation != 1 || taken is not null)
        {
            metadata = new BitmapMetadata("jpg");
            if (orientation != 1)
                metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)orientation);
            if (taken is not null)
                metadata.SetQuery(
                    dateTimeFallback ? "/app1/ifd/{ushort=306}" : "/app1/ifd/exif/{ushort=36867}", taken);
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Escribe un TIFF mínimo con una previa JPEG embebida (IFD 0x0201/0x0202). Con
    /// <paramref name="containerTaken"/> añade un IFD EXIF (0x8769) con DateTimeOriginal (0x9003);
    /// <paramref name="previewTaken"/> va en el EXIF de la propia previa.
    /// </summary>
    public static void WriteRawWithEmbeddedJpeg(string path, int width, int height, int orientation,
        string? previewTaken = null, string? containerTaken = null)
    {
        byte[] jpeg = EncodeJpeg(width, height, orientation, previewTaken);
        const int ifdOffset = 8;
        int entryCount = containerTaken is null ? 2 : 3;
        int exifOffset = ifdOffset + 2 + entryCount * 12 + 4;
        const int exifIfdSize = 2 + 12 + 4;
        byte[] date = containerTaken is null ? [] : System.Text.Encoding.ASCII.GetBytes(containerTaken + "\0");
        int dateOffset = exifOffset + exifIfdSize;
        int jpegOffset = containerTaken is null ? exifOffset : dateOffset + date.Length;

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((byte)'I');
            writer.Write((byte)'I');
            writer.Write((ushort)42);
            writer.Write((uint)ifdOffset);
            writer.Write((ushort)entryCount);
            writer.Write((ushort)0x0201);
            writer.Write((ushort)4);
            writer.Write((uint)1);
            writer.Write((uint)jpegOffset);
            writer.Write((ushort)0x0202);
            writer.Write((ushort)4);
            writer.Write((uint)1);
            writer.Write((uint)jpeg.Length);
            if (containerTaken is not null)
            {
                writer.Write((ushort)0x8769);
                writer.Write((ushort)4);
                writer.Write((uint)1);
                writer.Write((uint)exifOffset);
            }
            writer.Write((uint)0);

            if (containerTaken is not null)
            {
                writer.Write((ushort)1);
                writer.Write((ushort)0x9003);
                writer.Write((ushort)2);
                writer.Write((uint)date.Length);
                writer.Write((uint)dateOffset);
                writer.Write((uint)0);
                writer.Write(date);
            }
        }
        stream.Write(jpeg, 0, jpeg.Length);
        File.WriteAllBytes(path, stream.ToArray());
    }

    /// <summary>Decodifica un JPEG en memoria.</summary>
    public static BitmapSource Decode(byte[] jpeg)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

/// <summary>Directorio temporal aislado por prueba.</summary>
internal sealed class TempDir : IDisposable
{
    public string Root { get; }

    public TempDir()
    {
        Root = Path.Combine(Path.GetTempPath(), "argos-imaging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
    }
}
