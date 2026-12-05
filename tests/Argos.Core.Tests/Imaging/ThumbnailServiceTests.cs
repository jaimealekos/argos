using System.IO;
using System.Windows.Media.Imaging;
using Argos.Core.Imaging;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class ThumbnailServiceTests
{
    [Fact]
    public void GetOrCreateUsesCacheAndRegeneratesOnNewStamp()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(path, 40, 30, orientation: 1, taken: null);

        using var cache = BlobCache.OpenThumbs(tmp.Root, JournalMode.Delete);
        var service = new ThumbnailService(cache);

        byte[] first = service.GetOrCreate(1, path, mtimeUtc: 1000);
        Assert.Equal(first, service.TryGetCached(1, mtimeUtc: 1000));

        // Si la segunda llamada decodificara, el fichero borrado la haría fallar.
        File.Delete(path);
        byte[] second = service.GetOrCreate(1, path, mtimeUtc: 1000);
        Assert.Equal(first, second);

        // Otro sello obliga a regenerar: hace falta el fichero otra vez.
        Assert.Null(service.TryGetCached(1, mtimeUtc: 2000));
        Synthetic.WriteJpeg(path, 40, 30, orientation: 1, taken: null);
        byte[] third = service.GetOrCreate(1, path, mtimeUtc: 2000);
        Assert.NotNull(third);
        Assert.Equal(third, service.TryGetCached(1, mtimeUtc: 2000));
    }

    [Fact]
    public void CreateProducesJpegWithLongSide512()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "grande.jpg");
        Synthetic.WriteJpeg(path, 6000, 4000, orientation: 1, taken: null);

        byte[] jpeg = ThumbnailService.Create(path, out _);
        BitmapSource thumbnail = Synthetic.Decode(jpeg);

        Assert.Equal(512, thumbnail.PixelWidth);
        Assert.Equal(341, thumbnail.PixelHeight);
    }

    [Fact]
    public void CreateAppliesOrientation()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "vertical.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 6, taken: null);

        byte[] jpeg = ThumbnailService.Create(path, out _);
        BitmapSource thumbnail = Synthetic.Decode(jpeg);

        Assert.Equal(300, thumbnail.PixelWidth);
        Assert.Equal(400, thumbnail.PixelHeight);
    }
}
