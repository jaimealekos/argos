using System.IO;
using System.Windows.Media.Imaging;
using Argos.Core.Imaging;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class RawPreviewTests
{
    [Fact]
    public void ReadUsesEmbeddedJpegDimensionsAndOrientation()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "sintetico.arw");
        Synthetic.WriteRawWithEmbeddedJpeg(path, 200, 150, orientation: 6);

        ImageInfo info = ImageProbe.Read(path);

        Assert.Equal(150, info.Width);
        Assert.Equal(200, info.Height);
        Assert.Equal(6, info.Orientation);
    }

    [Fact]
    public void LoadUsesEmbeddedJpegPreview()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "sintetico.arw");
        Synthetic.WriteRawWithEmbeddedJpeg(path, 200, 150, orientation: 6);

        BitmapSource loaded = ImageLoader.Load(path, maxLongSide: 0);

        Assert.Equal(150, loaded.PixelWidth);
        Assert.Equal(200, loaded.PixelHeight);
    }

    [Fact]
    public void ReadPrefersContainerDateOverPreviewDate()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "corregido.dng");
        Synthetic.WriteRawWithEmbeddedJpeg(path, 200, 150, orientation: 1,
            previewTaken: "2026:02:23 01:29:12", containerTaken: "1996:01:01 00:00:00");

        ImageInfo info = ImageProbe.Read(path);

        Assert.Equal("1996-01-01T00:00:00", info.Taken);
    }

    [Fact]
    public void ReadFallsBackToPreviewDateWithoutContainerDate()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "sin-fecha-propia.arw");
        Synthetic.WriteRawWithEmbeddedJpeg(path, 200, 150, orientation: 1, previewTaken: "1978:01:01 00:00:00");

        ImageInfo info = ImageProbe.Read(path);

        Assert.Equal("1978-01-01T00:00:00", info.Taken);
    }

    [Fact]
    public void MissingRawPropagatesIoException()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "noexiste.arw");

        Assert.Throws<FileNotFoundException>(() => ImageProbe.Read(path));
        Assert.Throws<FileNotFoundException>(() => ImageLoader.Load(path, maxLongSide: 100));
    }
}
