using System.IO;
using System.Windows.Media.Imaging;
using Argos.Core.Storage;

namespace Argos.Core.Imaging;

/// <summary>Miniaturas JPEG de 512 px en la caché de blobs, regenerables.</summary>
public sealed class ThumbnailService
{
    /// <summary>Lado largo de la miniatura.</summary>
    public const int LongSide = 512;

    /// <summary>Calidad del JPEG de la miniatura.</summary>
    public const int JpegQuality = 85;

    private readonly BlobCache _cache;

    /// <summary>Crea el servicio sobre la caché de miniaturas.</summary>
    public ThumbnailService(BlobCache cache)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    /// <summary>Devuelve la miniatura de la caché solo si el sello coincide.</summary>
    public byte[]? TryGetCached(long photoId, long mtimeUtc) => _cache.Get(photoId, mtimeUtc);

    /// <summary>Devuelve la miniatura cacheada o la crea, la guarda con el sello y la devuelve.</summary>
    public byte[] GetOrCreate(long photoId, string absolutePath, long mtimeUtc)
    {
        byte[]? cached = _cache.Get(photoId, mtimeUtc);
        if (cached is not null)
            return cached;

        byte[] jpeg = Create(absolutePath, out _);
        _cache.Put(photoId, jpeg, mtimeUtc);
        return jpeg;
    }

    /// <summary>Crea la miniatura JPEG con orientación aplicada y calcula su huella perceptual.</summary>
    public static byte[] Create(string absolutePath, out long phash)
    {
        BitmapSource bitmap = ImageLoader.Load(absolutePath, LongSide);
        phash = PerceptualHash.Compute(bitmap);

        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
