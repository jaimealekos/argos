using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Argos.Core.Model;

namespace Argos.Core.Imaging;

/// <summary>Metadatos básicos de una imagen, con las dimensiones ya orientadas como se ven.</summary>
public sealed record ImageInfo(int Width, int Height, int Orientation, string? Taken);

/// <summary>WIC no reconoce el formato o falta el códec.</summary>
public sealed class NotSupportedImageException : Exception
{
    /// <summary>Crea la excepción con el fichero y el detalle técnico.</summary>
    public NotSupportedImageException(string fileName, string detail)
        : base(Message(fileName, detail))
    {
    }

    /// <summary>Crea la excepción con el fichero, el detalle y la causa original.</summary>
    public NotSupportedImageException(string fileName, string detail, Exception inner)
        : base(Message(fileName, detail), inner)
    {
    }

    private static string Message(string fileName, string detail) =>
        $"No se pudo leer '{Path.GetFileName(fileName)}': formato no admitido o códec no instalado ({detail}).";
}

/// <summary>Lee las cabeceras de una imagen sin decodificar píxeles.</summary>
public static class ImageProbe
{
    private const string JpegOrientation = "/app1/ifd/{ushort=274}";
    private const string TiffOrientation = "/ifd/{ushort=274}";
    private const string ExifDateTimeOriginal = "/app1/ifd/exif/{ushort=36867}";
    private const string TiffDateTime = "/app1/ifd/{ushort=306}";

    /// <summary>Lee ancho, alto (orientados), orientación EXIF y fecha de toma; sin decodificar píxeles.</summary>
    public static ImageInfo Read(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));

        if (MediaFormats.IsRaw(path))
        {
            RawPreview.Preview? preview = RawPreview.TryExtract(path);
            if (preview is null)
                throw new NotSupportedImageException(path, "el RAW no contiene una previa JPEG legible");

            RawPreview.Preview p = preview.Value;
            (int width, int height) = Orient(p.Width, p.Height, p.Orientation);
            string? taken = PhotoDate.FromExif(p.ContainerTaken) ?? TryReadTakenFromBytes(p.Jpeg);
            return new ImageInfo(width, height, p.Orientation, taken);
        }

        using FileStream stream = OpenRead(path);
        BitmapFrame frame = ProbeFrame(stream, path);
        int orientedWidth = frame.PixelWidth;
        int orientedHeight = frame.PixelHeight;
        int orientation = QueryOrientation(frame.Metadata as BitmapMetadata);
        (orientedWidth, orientedHeight) = Orient(orientedWidth, orientedHeight, orientation);
        return new ImageInfo(orientedWidth, orientedHeight, orientation, QueryTaken(frame.Metadata as BitmapMetadata));
    }

    /// <summary>Abre un fichero para lectura compartida y secuencial.</summary>
    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1 << 16, FileOptions.SequentialScan);

    /// <summary>Crea el decodificador y devuelve el primer fotograma; solo cabeceras.</summary>
    internal static BitmapFrame ProbeFrame(Stream stream, string path)
    {
        BitmapDecoder decoder;
        try
        {
            // `None` (+ DelayCreation) lee solo cabeceras: `OnLoad` descodificaba la imagen entera
            // (~200 ms por JPEG de 24 MP). Quien llama debe consultar el fotograma dentro del
            // `using` del flujo, mientras siga abierto.
            decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
                BitmapCacheOption.None);
        }
        catch (Exception ex) when (IsFormatError(ex))
        {
            throw new NotSupportedImageException(path, Describe(ex), ex);
        }

        if (decoder.Frames.Count == 0)
            throw new NotSupportedImageException(path, "el fichero no contiene imágenes");

        return decoder.Frames[0];
    }

    /// <summary>Orientation EXIF 1..8; 1 si no hay etiqueta válida.</summary>
    internal static int QueryOrientation(BitmapMetadata? metadata)
    {
        if (metadata is null)
            return 1;

        foreach (string query in new[] { JpegOrientation, TiffOrientation })
        {
            if (TryQuery(metadata, query) is { } value && ToInt(value) is int orientation and >= 1 and <= 8)
                return orientation;
        }
        return 1;
    }

    /// <summary>Fecha de toma en ISO 8601, o null si no hay EXIF utilizable.</summary>
    internal static string? QueryTaken(BitmapMetadata? metadata)
    {
        if (metadata is null)
            return null;

        string? raw = QueryString(metadata, ExifDateTimeOriginal) ?? QueryString(metadata, TiffDateTime);
        return PhotoDate.FromExif(raw);
    }

    /// <summary>GetQuery lanza en varios contenedores: aquí se absorbe y se trata como ausencia.</summary>
    internal static object? TryQuery(BitmapMetadata metadata, string query)
    {
        try
        {
            return metadata.GetQuery(query);
        }
        catch (Exception ex) when (ex is NotSupportedException or COMException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Verdadero para los fallos que significan «formato no admitido».</summary>
    internal static bool IsFormatError(Exception ex) =>
        ex is FileFormatException or NotSupportedException or COMException or ArgumentException;

    /// <summary>Detalle breve y legible del fallo de decodificación.</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        FileFormatException => "datos de imagen no válidos",
        NotSupportedException => "códec no disponible",
        COMException com => $"error del códec 0x{com.HResult:X8}",
        ArgumentException => "cabeceras no válidas",
        _ => ex.Message,
    };

    private static (int Width, int Height) Orient(int width, int height, int orientation) =>
        orientation is >= 5 and <= 8 ? (height, width) : (width, height);

    private static string? QueryString(BitmapMetadata metadata, string query) =>
        TryQuery(metadata, query) as string;

    private static int? ToInt(object? value) => value switch
    {
        ushort u => u,
        short s => s,
        int i => i,
        uint ui => (int)ui,
        long l => (int)l,
        _ => null,
    };

    /// <summary>
    /// Lee la fecha de la previa embebida. La fecha es opcional: si la previa no se puede
    /// decodificar o no trae EXIF, se trata como ausencia (null) y no se invalida el RAW.
    /// </summary>
    private static string? TryReadTakenFromBytes(byte[] jpeg)
    {
        try
        {
            using var stream = new MemoryStream(jpeg, writable: false);
            BitmapFrame frame = ProbeFrame(stream, "previa RAW");
            return QueryTaken(frame.Metadata as BitmapMetadata);
        }
        catch (NotSupportedImageException)
        {
            return null;
        }
    }
}
