using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Imaging;

namespace Argos.Core.Collections;

/// <summary>Rectángulo de recorte normalizado (0..1) sobre la foto ya orientada por el EXIF.</summary>
public readonly record struct CoverCrop(double X, double Y, double Width, double Height)
{
    private const double Tolerance = 1e-6;

    /// <summary>Verdadero si el rectángulo cabe dentro de la foto y tiene área.</summary>
    public bool IsValid =>
        double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0 && X >= 0 && Y >= 0 &&
        X + Width <= 1 + Tolerance && Y + Height <= 1 + Tolerance;
}

/// <summary>Foto guardada como portada de una colección y el encuadre con que se recortó.</summary>
public sealed record SavedCover(string PhotoPath, CoverCrop Crop);

/// <summary>
/// Geometría del encuadre de la foto de portada: escala mínima que cubre el marco, zoom máximo,
/// desplazamiento limitado al interior de la foto y conversión al rectángulo normalizado que se guarda.
/// </summary>
public sealed class CoverViewport
{
    /// <summary>El zoom máximo es este múltiplo de la escala mínima.</summary>
    public const double MaxZoom = 4.0;

    /// <summary>Crea el encuadre para una foto y un marco de tamaño fijo.</summary>
    public CoverViewport(double photoWidth, double photoHeight, double frameWidth, double frameHeight)
    {
        if (!(photoWidth > 0) || !double.IsFinite(photoWidth))
            throw new ArgumentOutOfRangeException(nameof(photoWidth), "La foto debe tener ancho positivo.");
        if (!(photoHeight > 0) || !double.IsFinite(photoHeight))
            throw new ArgumentOutOfRangeException(nameof(photoHeight), "La foto debe tener alto positivo.");
        if (!(frameWidth > 0) || !double.IsFinite(frameWidth))
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "El marco debe tener ancho positivo.");
        if (!(frameHeight > 0) || !double.IsFinite(frameHeight))
            throw new ArgumentOutOfRangeException(nameof(frameHeight), "El marco debe tener alto positivo.");

        PhotoWidth = photoWidth;
        PhotoHeight = photoHeight;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        MinScale = Math.Max(frameWidth / photoWidth, frameHeight / photoHeight);
        MaxScale = MinScale * MaxZoom;
    }

    /// <summary>Ancho de la foto orientada, en píxeles.</summary>
    public double PhotoWidth { get; }

    /// <summary>Alto de la foto orientada, en píxeles.</summary>
    public double PhotoHeight { get; }

    /// <summary>Ancho del marco de portada, en unidades de pantalla.</summary>
    public double FrameWidth { get; }

    /// <summary>Alto del marco de portada, en unidades de pantalla.</summary>
    public double FrameHeight { get; }

    /// <summary>Escala a la que la foto cubre el marco entero sin dejar huecos.</summary>
    public double MinScale { get; }

    /// <summary>Escala máxima de zoom, <see cref="MaxZoom"/> veces la mínima.</summary>
    public double MaxScale { get; }

    /// <summary>Limita una escala al rango permitido.</summary>
    public double ClampScale(double scale) => Math.Clamp(scale, MinScale, MaxScale);

    /// <summary>Limita el desplazamiento para que el marco nunca salga de la foto.</summary>
    public (double X, double Y) ClampOffset(double offsetX, double offsetY, double scale)
    {
        scale = ClampScale(scale);
        double minX = FrameWidth - PhotoWidth * scale;
        double minY = FrameHeight - PhotoHeight * scale;
        return (Math.Clamp(offsetX, minX, 0), Math.Clamp(offsetY, minY, 0));
    }

    /// <summary>Convierte escala y desplazamiento en el rectángulo normalizado que se guarda.</summary>
    public CoverCrop ToCrop(double offsetX, double offsetY, double scale)
    {
        scale = ClampScale(scale);
        (double x, double y) = ClampOffset(offsetX, offsetY, scale);

        double displayedWidth = PhotoWidth * scale;
        double displayedHeight = PhotoHeight * scale;
        double cropX = Math.Clamp(-x / displayedWidth, 0, 1);
        double cropY = Math.Clamp(-y / displayedHeight, 0, 1);
        double cropWidth = Math.Min(FrameWidth / displayedWidth, 1 - cropX);
        double cropHeight = Math.Min(FrameHeight / displayedHeight, 1 - cropY);
        return new CoverCrop(cropX, cropY, cropWidth, cropHeight);
    }

    /// <summary>Recupera escala y desplazamiento de un encuadre guardado.</summary>
    public (double Scale, double OffsetX, double OffsetY) FromCrop(CoverCrop crop)
    {
        if (!crop.IsValid)
            throw new ArgumentException("El rectángulo de recorte no cabe dentro de la foto.", nameof(crop));

        double scale = ClampScale(Math.Max(
            FrameWidth / (crop.Width * PhotoWidth),
            FrameHeight / (crop.Height * PhotoHeight)));

        // Si el zoom pedido se limita (caras pequeñas), se mantiene el centro del recorte en el
        // centro del marco en vez de anclar su esquina superior izquierda.
        double centerX = (crop.X + crop.Width / 2) * PhotoWidth;
        double centerY = (crop.Y + crop.Height / 2) * PhotoHeight;
        double offsetX = FrameWidth / 2 - centerX * scale;
        double offsetY = FrameHeight / 2 - centerY * scale;
        (offsetX, offsetY) = ClampOffset(offsetX, offsetY, scale);
        return (scale, offsetX, offsetY);
    }
}

/// <summary>
/// Foto de portada de una colección: geometría del encuadre y guardado en <c>&lt;colección&gt;\_argos</c>.
/// Nunca toca el original: solo escribe <c>cover.jpg</c> y <c>cover.json</c> junto a los datos de Argos.
/// </summary>
public static class CollectionCover
{
    /// <summary>Carpeta de datos de Argos dentro de la colección.</summary>
    public const string ArgosFolderName = "_argos";

    /// <summary>Nombre del recorte renderizado.</summary>
    public const string CoverFileName = "cover.jpg";

    /// <summary>Nombre del encuadre guardado.</summary>
    public const string CropFileName = "cover.json";

    /// <summary>Calidad JPEG del recorte (alta, sin llegar a 100).</summary>
    public const int JpegQuality = 92;

    /// <summary>
    /// Tolerancia relativa al comprobar que el recorte tiene la proporción de la portada:
    /// 0,01 admite un 1 % de diferencia. El redondeo de píxeles al cargar la foto en tamaños
    /// distintos hace que un encuadre exacto en pantalla difiera en milésimas al guardarlo.
    /// </summary>
    public const double CropAspectTolerance = 0.01;

    /// <summary>Ruta del recorte renderizado.</summary>
    public static string CoverPath(string collectionRoot) =>
        Path.Combine(collectionRoot, ArgosFolderName, CoverFileName);

    /// <summary>Ruta del encuadre guardado.</summary>
    public static string CropPath(string collectionRoot) =>
        Path.Combine(collectionRoot, ArgosFolderName, CropFileName);

    /// <summary>Verdadero si la colección tiene una portada propia.</summary>
    public static bool HasCover(string collectionRoot) => File.Exists(CoverPath(collectionRoot));

    /// <summary>Verdadero si la foto está dentro de la carpeta de la colección.</summary>
    public static bool IsInside(string collectionRoot, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot) || string.IsNullOrWhiteSpace(imagePath))
            return false;

        string root = NormalizeRoot(collectionRoot);
        string file = Path.GetFullPath(imagePath);
        if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;

        string relative = Path.GetRelativePath(root, file);
        string firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return !string.Equals(firstSegment, ArgosFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lee el encuadre guardado; null si no hay o no se puede leer.</summary>
    public static SavedCover? Read(string collectionRoot)
    {
        string file = CropPath(collectionRoot);
        try
        {
            if (!File.Exists(file))
                return null;

            CoverFile? json = JsonSerializer.Deserialize<CoverFile>(File.ReadAllBytes(file));
            if (json is null || string.IsNullOrWhiteSpace(json.Photo) || json.Crop is null)
                return Invalid(file, "contenido no válido");

            var crop = new CoverCrop(json.Crop.X, json.Crop.Y, json.Crop.Width, json.Crop.Height);
            return crop.IsValid
                ? new SavedCover(json.Photo, crop)
                : Invalid(file, "rectángulo de recorte no válido");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Invalid(file, ex.Message);
        }
    }

    private static SavedCover? Invalid(string file, string reason)
    {
        Trace.TraceWarning($"No puedo usar el encuadre de portada '{file}': {reason}. Se ignora.");
        return null;
    }

    /// <summary>Ruta absoluta de la foto guardada, o null si ya no está dentro de la colección.</summary>
    public static string? ResolvePhotoPath(string collectionRoot, SavedCover saved)
    {
        if (saved is null)
            throw new ArgumentNullException(nameof(saved));

        string full = Path.GetFullPath(Path.Combine(collectionRoot, saved.PhotoPath));
        return IsInside(collectionRoot, full) ? full : null;
    }

    /// <summary>Verdadero si la foto elegida es la misma que la guardada.</summary>
    public static bool SamePhoto(string collectionRoot, string storedRelativePath, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(storedRelativePath) || string.IsNullOrWhiteSpace(imagePath))
            return false;

        string stored = Path.GetFullPath(Path.Combine(collectionRoot, storedRelativePath));
        return IsInside(collectionRoot, stored) &&
               string.Equals(stored, Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Renderiza el recorte a <paramref name="targetWidth"/>×<paramref name="targetHeight"/> y guarda la
    /// foto y el encuadre de forma atómica. Devuelve el JPEG escrito.
    /// </summary>
    public static byte[] Save(string collectionRoot, string imagePath, CoverCrop crop,
        int targetWidth, int targetHeight)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (string.IsNullOrWhiteSpace(imagePath))
            throw new ArgumentException("La ruta de la foto no puede estar vacía.", nameof(imagePath));
        if (!crop.IsValid)
            throw new ArgumentException("El rectángulo de recorte no cabe dentro de la foto.", nameof(crop));
        if (targetWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetWidth), "El ancho de salida debe ser positivo.");
        if (targetHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetHeight), "El alto de salida debe ser positivo.");
        if (!IsInside(collectionRoot, imagePath))
        {
            throw new ArgumentException(
                "La foto elegida está fuera de la carpeta de la colección o dentro de su carpeta de datos _argos.",
                nameof(imagePath));
        }
        if (!File.Exists(imagePath))
            throw new FileNotFoundException("No se encuentra la foto elegida.", imagePath);

        int maxLongSide = (int)Math.Ceiling(Math.Max(targetWidth / crop.Width, targetHeight / crop.Height));
        BitmapSource oriented = ImageLoader.Load(imagePath, maxLongSide);
        double cropAspect = crop.Width * oriented.PixelWidth / (crop.Height * oriented.PixelHeight);
        double outputAspect = (double)targetWidth / targetHeight;
        if (Math.Abs(cropAspect / outputAspect - 1) > CropAspectTolerance)
        {
            throw new ArgumentException(
                $"El recorte tiene proporción {cropAspect:0.####} y la portada {outputAspect:0.####}; deben coincidir.",
                nameof(crop));
        }

        BitmapSource cropped = CropPhoto(oriented, crop);
        byte[] jpeg = EncodeJpeg(Render(cropped, targetWidth, targetHeight));

        string argosDir = Path.Combine(collectionRoot, ArgosFolderName);
        Directory.CreateDirectory(argosDir);

        string relative = Path.GetRelativePath(Path.GetFullPath(collectionRoot), Path.GetFullPath(imagePath));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new CoverFile(
            relative, new CropFile(crop.X, crop.Y, crop.Width, crop.Height)));
        WritePairAtomic(CropPath(collectionRoot), json, CoverPath(collectionRoot), jpeg);
        return jpeg;
    }

    /// <summary>Borra la portada propia de la colección (nunca las fotos).</summary>
    public static void Remove(string collectionRoot)
    {
        string cover = CoverPath(collectionRoot);
        if (File.Exists(cover))
            File.Delete(cover);

        string crop = CropPath(collectionRoot);
        if (File.Exists(crop))
            File.Delete(crop);
    }

    /// <summary>
    /// Recorta una foto ya orientada al encuadre normalizado, sin escribir nada. Lo usan la portada
    /// de colección y el retrato de una persona.
    /// </summary>
    public static BitmapSource CropPhoto(BitmapSource photo, CoverCrop crop)
    {
        if (photo is null)
            throw new ArgumentNullException(nameof(photo));
        if (!crop.IsValid)
            throw new ArgumentException("El rectángulo de recorte no cabe dentro de la foto.", nameof(crop));

        return new CroppedBitmap(photo, SourceRect(photo, crop));
    }

    private static Int32Rect SourceRect(BitmapSource photo, CoverCrop crop)
    {
        double left = crop.X * photo.PixelWidth;
        double top = crop.Y * photo.PixelHeight;
        double right = (crop.X + crop.Width) * photo.PixelWidth;
        double bottom = (crop.Y + crop.Height) * photo.PixelHeight;

        int x = Math.Clamp((int)Math.Floor(left), 0, photo.PixelWidth - 1);
        int y = Math.Clamp((int)Math.Floor(top), 0, photo.PixelHeight - 1);
        int rightPixel = Math.Clamp((int)Math.Ceiling(right), x + 1, photo.PixelWidth);
        int bottomPixel = Math.Clamp((int)Math.Ceiling(bottom), y + 1, photo.PixelHeight);
        return new Int32Rect(x, y, rightPixel - x, bottomPixel - y);
    }

    private static BitmapSource Render(BitmapSource source, int width, int height)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (DrawingContext context = visual.RenderOpen())
            context.DrawImage(source, new Rect(0, 0, width, height));

        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private static byte[] EncodeJpeg(BitmapSource bitmap)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// Escribe los dos temporales y después reemplaza primero el encuadre y luego el recorte, para que
    /// el JSON y el JPEG no queden desparejados si algo falla a mitad.
    /// </summary>
    private static void WritePairAtomic(string cropPath, byte[] crop, string coverPath, byte[] cover)
    {
        string cropTemp = cropPath + ".tmp";
        string coverTemp = coverPath + ".tmp";
        try
        {
            File.WriteAllBytes(cropTemp, crop);
            File.WriteAllBytes(coverTemp, cover);
            File.Move(cropTemp, cropPath, overwrite: true);
            File.Move(coverTemp, coverPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(cropTemp))
                File.Delete(cropTemp);
            if (File.Exists(coverTemp))
                File.Delete(coverTemp);
        }
    }

    private static string NormalizeRoot(string root) =>
        Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private sealed record CoverFile(
        [property: JsonPropertyName("photo")] string Photo,
        [property: JsonPropertyName("crop")] CropFile? Crop);

    private sealed record CropFile(
        [property: JsonPropertyName("x")] double X,
        [property: JsonPropertyName("y")] double Y,
        [property: JsonPropertyName("width")] double Width,
        [property: JsonPropertyName("height")] double Height);
}
