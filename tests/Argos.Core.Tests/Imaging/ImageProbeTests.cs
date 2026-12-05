using System.IO;
using Argos.Core.Imaging;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class ImageProbeTests
{
    [Theory]
    [InlineData(1, 400, 300)]
    [InlineData(2, 400, 300)]
    [InlineData(3, 400, 300)]
    [InlineData(4, 400, 300)]
    [InlineData(5, 300, 400)]
    [InlineData(6, 300, 400)]
    [InlineData(7, 300, 400)]
    [InlineData(8, 300, 400)]
    public void ReadReportsOrientedDimensions(int orientation, int expectedWidth, int expectedHeight)
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, $"o{orientation}.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation, taken: null);

        ImageInfo info = ImageProbe.Read(path);

        Assert.Equal(expectedWidth, info.Width);
        Assert.Equal(expectedHeight, info.Height);
        Assert.Equal(orientation, info.Orientation);
    }

    [Fact]
    public void ReadWithoutOrientationTagUsesOne()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "normal.jpg");
        Synthetic.WriteJpeg(path, 400, 300, orientation: 1, taken: null);

        ImageInfo info = ImageProbe.Read(path);

        Assert.Equal(400, info.Width);
        Assert.Equal(300, info.Height);
        Assert.Equal(1, info.Orientation);
    }

    [Fact]
    public void ReadParsesExifDate()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "fecha.jpg");
        Synthetic.WriteJpeg(path, 100, 80, orientation: 1, taken: "1989:08:11 13:00:00");

        Assert.Equal("1989-08-11T13:00:00", ImageProbe.Read(path).Taken);
    }

    [Fact]
    public void ReadFallsBackToDateTimeTag()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "fecha-respaldo.jpg");
        Synthetic.WriteJpeg(path, 100, 80, orientation: 1, taken: "1992:02:03 08:30:00",
            dateTimeFallback: true);

        Assert.Equal("1992-02-03T08:30:00", ImageProbe.Read(path).Taken);
    }

    [Fact]
    public void ReadWithoutDateReturnsNull()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "sinfecha.jpg");
        Synthetic.WriteJpeg(path, 100, 80, orientation: 1, taken: null);

        Assert.Null(ImageProbe.Read(path).Taken);
    }

    [Fact]
    public void ReadRejectsRenamedTextFile()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "falso.jpg");
        File.WriteAllText(path, "esto no es una imagen");

        Assert.Throws<NotSupportedImageException>(() => ImageProbe.Read(path));
    }

    [Fact]
    public void ReadMissingFileLeavesIoException()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "noexiste.jpg");

        Assert.Throws<FileNotFoundException>(() => ImageProbe.Read(path));
    }
}
