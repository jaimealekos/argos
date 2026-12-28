using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Tests.Imaging;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class CollectionCoverTests
{
    private static readonly double FrameWidth = 320;
    private static readonly double FrameHeight = 200;

    [Fact]
    public void MinScale_CoversFrameForLandscapeAndPortrait()
    {
        var landscape = new CoverViewport(4000, 3000, FrameWidth, FrameHeight);
        Assert.Equal(0.08, landscape.MinScale, 6);
        Assert.True(4000 * landscape.MinScale >= FrameWidth);
        Assert.True(3000 * landscape.MinScale >= FrameHeight);

        var portrait = new CoverViewport(3000, 4000, FrameWidth, FrameHeight);
        Assert.Equal(320.0 / 3000, portrait.MinScale, 6);
        Assert.True(3000 * portrait.MinScale >= FrameWidth);
        Assert.True(4000 * portrait.MinScale >= FrameHeight);
    }

    [Fact]
    public void Zoom_IsClampedBetweenMinAndFourTimesMin()
    {
        var viewport = new CoverViewport(4000, 3000, FrameWidth, FrameHeight);

        Assert.Equal(viewport.MinScale, viewport.ClampScale(0));
        Assert.Equal(viewport.MinScale * CoverViewport.MaxZoom, viewport.ClampScale(double.MaxValue));
        Assert.Equal(viewport.MinScale, viewport.MaxScale / CoverViewport.MaxZoom, 9);
    }

    [Fact]
    public void Offset_IsClampedSoFrameNeverLeavesThePhoto()
    {
        var viewport = new CoverViewport(4000, 3000, FrameWidth, FrameHeight);
        double scale = viewport.MinScale * 2;

        (double x, double y) = viewport.ClampOffset(10_000, 10_000, scale);
        Assert.Equal(0, x);
        Assert.Equal(0, y);

        (x, y) = viewport.ClampOffset(-10_000, -10_000, scale);
        Assert.Equal(FrameWidth - viewport.PhotoWidth * scale, x);
        Assert.Equal(FrameHeight - viewport.PhotoHeight * scale, y);
        Assert.True(x <= 0 && y <= 0);
    }

    [Fact]
    public void ToCrop_ReturnsNormalizedRectWithFrameAspect()
    {
        var viewport = new CoverViewport(4000, 3000, FrameWidth, FrameHeight);
        double scale = viewport.MinScale * 1.7;

        CoverCrop crop = viewport.ToCrop(-300, -120, scale);

        Assert.True(crop.IsValid);
        Assert.InRange(crop.X, 0, 1);
        Assert.InRange(crop.Y, 0, 1);
        Assert.InRange(crop.X + crop.Width, 0, 1.000001);
        Assert.InRange(crop.Y + crop.Height, 0, 1.000001);
        Assert.Equal(FrameWidth, crop.Width * 4000 * scale, 6);
        Assert.Equal(FrameHeight, crop.Height * 3000 * scale, 6);
        Assert.Equal(FrameWidth / FrameHeight, crop.Width * 4000 / (crop.Height * 3000), 6);
    }

    [Fact]
    public void FromCrop_RoundTripsTheSavedFraming()
    {
        foreach ((double width, double height) in new[] { (4000d, 3000d), (3000d, 4000d) })
        {
            var viewport = new CoverViewport(width, height, FrameWidth, FrameHeight);
            var original = viewport.ToCrop(-20, -10, viewport.MinScale * 2.3);

            (double scale, double offsetX, double offsetY) = viewport.FromCrop(original);
            CoverCrop roundTrip = viewport.ToCrop(offsetX, offsetY, scale);

            Assert.Equal(original.X, roundTrip.X, 5);
            Assert.Equal(original.Y, roundTrip.Y, 5);
            Assert.Equal(original.Width, roundTrip.Width, 5);
            Assert.Equal(original.Height, roundTrip.Height, 5);
        }
    }

    [Fact]
    public void FromCrop_WhenTheZoomIsLimited_KeepsTheCropCenterCenteredInTheFrame()
    {
        var viewport = new CoverViewport(4000, 3000, FrameWidth, FrameHeight);
        var tiny = new CoverCrop(0.40, 0.40, 0.05, 0.05);
        double scale = viewport.MaxScale;

        (double returnedScale, double offsetX, double offsetY) = viewport.FromCrop(tiny);
        Assert.Equal(scale, returnedScale, 9);
        CoverCrop shown = viewport.ToCrop(offsetX, offsetY, returnedScale);

        Assert.Equal(tiny.X + tiny.Width / 2, shown.X + shown.Width / 2, 9);
        Assert.Equal(tiny.Y + tiny.Height / 2, shown.Y + shown.Height / 2, 9);
        Assert.True(offsetX > -tiny.X * 4000 * scale);
        Assert.True(offsetY > -tiny.Y * 3000 * scale);
    }

    [Fact]
    public void Save_WritesCoverAndCropInsideArgosOnly()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, width: 400, height: 300, orientation: 1, taken: null);
        byte[] original = File.ReadAllBytes(photo);

        byte[] jpeg = CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0.1, 1, 0.8333333), 640, 400);

        string cover = CollectionCover.CoverPath(tmp.Root);
        string cropFile = CollectionCover.CropPath(tmp.Root);
        Assert.True(File.Exists(cover));
        Assert.True(File.Exists(cropFile));
        Assert.Equal(jpeg, File.ReadAllBytes(cover));
        Assert.Equal(original, File.ReadAllBytes(photo));
        Assert.True(CollectionCover.HasCover(tmp.Root));
        Assert.Equal(new[] { "_argos", "foto.jpg" }, Directory.GetFileSystemEntries(tmp.Root)
            .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray());

        BitmapSource rendered = ImageLoader.Load(cover, maxLongSide: 0);
        Assert.Equal(640, rendered.PixelWidth);
        Assert.Equal(400, rendered.PixelHeight);

        SavedCover? saved = CollectionCover.Read(tmp.Root);
        Assert.NotNull(saved);
        Assert.Equal("foto.jpg", saved!.PhotoPath);
        Assert.Equal(0, saved.Crop.X, 6);
        Assert.Equal(0.1, saved.Crop.Y, 6);
        Assert.Equal(1, saved.Crop.Width, 6);
        Assert.Equal(0.8333333, saved.Crop.Height, 6);
        Assert.Equal(photo, CollectionCover.ResolvePhotoPath(tmp.Root, saved));
    }

    [Fact]
    public void Save_AcceptsACropAspectWithinOnePercent()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        // 1001×625 tiene proporción 1,6016: dentro del 1 % de la portada 1,6.
        Synthetic.WriteJpeg(photo, 1001, 625, orientation: 1, taken: null);

        CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 1), 1600, 1000);

        BitmapSource rendered = ImageLoader.Load(CollectionCover.CoverPath(tmp.Root), maxLongSide: 0);
        Assert.Equal(1600, rendered.PixelWidth);
        Assert.Equal(1000, rendered.PixelHeight);
    }

    [Fact]
    public void Save_RejectsACropAspectBeyondOnePercent()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, 400, 300, orientation: 1, taken: null);

        var error = Assert.Throws<ArgumentException>(() =>
            CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 0.7843137254901961), 640, 400));

        Assert.Contains("proporción", error.Message);
        Assert.False(CollectionCover.HasCover(tmp.Root));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
    }

    [Fact]
    public void Save_AcceptsACropComputedFromAPreviewOfAnOddSizedPhoto()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "impar.jpg");
        Synthetic.WriteJpeg(photo, 3001, 2003, orientation: 1, taken: null);

        // El diálogo carga a 2400 px de lado largo y calcula el recorte con esas dimensiones.
        BitmapSource preview = ImageLoader.Load(photo, maxLongSide: 2400);
        var viewport = new CoverViewport(preview.PixelWidth, preview.PixelHeight, FrameWidth, FrameHeight);
        CoverCrop crop = viewport.ToCrop(0, 0, viewport.MinScale);

        // Al guardar se vuelve a cargar la foto con otro tamaño: el redondeo cambia la proporción.
        CollectionCover.Save(tmp.Root, photo, crop, 1200, 750);

        BitmapSource rendered = ImageLoader.Load(CollectionCover.CoverPath(tmp.Root), maxLongSide: 0);
        Assert.Equal(1200, rendered.PixelWidth);
        Assert.Equal(750, rendered.PixelHeight);
    }

    [Fact]
    public void Save_UsesRelativeNotAbsoluteAspectTolerance()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        // 302×100 = 3,02: un 0,67 % más que la portada 3:1, pero 0,02 de diferencia absoluta.
        Synthetic.WriteJpeg(photo, 302, 100, orientation: 1, taken: null);

        CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 1), 600, 200);

        BitmapSource rendered = ImageLoader.Load(CollectionCover.CoverPath(tmp.Root), maxLongSide: 0);
        Assert.Equal(600, rendered.PixelWidth);
        Assert.Equal(200, rendered.PixelHeight);
    }

    [Fact]
    public void Save_AcceptsACropJustInsideTheRelativeTolerance()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, 1000, 1000, orientation: 1, taken: null);

        // (0,8072 / 0,5) = 1,6144: un 0,9 % por encima de la portada 1,6.
        CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0.25, 0.8072, 0.5), 640, 400);

        BitmapSource rendered = ImageLoader.Load(CollectionCover.CoverPath(tmp.Root), maxLongSide: 0);
        Assert.Equal(640, rendered.PixelWidth);
        Assert.Equal(400, rendered.PixelHeight);
    }

    [Fact]
    public void Save_RejectsACropJustBeyondTheRelativeTolerance()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, 1000, 1000, orientation: 1, taken: null);

        // (0,8088 / 0,5) = 1,6176: un 1,1 % por encima de la portada 1,6.
        var error = Assert.Throws<ArgumentException>(() =>
            CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0.25, 0.8088, 0.5), 640, 400));

        Assert.Contains("proporción", error.Message);
        Assert.False(CollectionCover.HasCover(tmp.Root));
    }

    [Fact]
    public void Save_RejectsACropWithTheWrongAspect()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, 400, 300, orientation: 1, taken: null);

        var error = Assert.Throws<ArgumentException>(() =>
            CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 0.8), 640, 400));

        Assert.Contains("proporción", error.Message);
        Assert.False(CollectionCover.HasCover(tmp.Root));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
    }

    [Fact]
    public void IsInside_RejectsPathsUnderTheArgosFolder()
    {
        using var tmp = new TempDir();
        string argos = Path.Combine(tmp.Root, "_argos");
        Directory.CreateDirectory(argos);
        string photo = Path.Combine(argos, "foto.jpg");
        Synthetic.WriteJpeg(photo, 100, 80, orientation: 1, taken: null);

        Assert.False(CollectionCover.IsInside(tmp.Root, photo));
        Assert.Throws<ArgumentException>(() =>
            CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 0.625), 640, 400));
    }

    [Fact]
    public void Save_RejectsAPhotoOutsideTheCollection()
    {
        using var collection = new TempDir();
        using var other = new TempDir();
        string photo = Path.Combine(other.Root, "fuera.jpg");
        Synthetic.WriteJpeg(photo, 400, 300, orientation: 1, taken: null);

        Assert.Throws<ArgumentException>(() =>
            CollectionCover.Save(collection.Root, photo, new CoverCrop(0, 0, 1, 1), 640, 400));
        Assert.False(CollectionCover.HasCover(collection.Root));
        Assert.False(File.Exists(CollectionCover.CropPath(collection.Root)));
    }

    [Fact]
    public void Save_AppliesExifOrientationToTheCrop()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "girada.jpg");
        // 400×300 con orientación 6: la foto que ve el usuario es 300×400 y su degradado va en vertical.
        Synthetic.WriteJpeg(photo, 400, 300, orientation: 6, taken: null);

        CollectionCover.Save(tmp.Root, photo, new CoverCrop(0.5, 0, 0.5, 0.234375), 640, 400);

        BitmapSource rendered = ImageLoader.Load(CollectionCover.CoverPath(tmp.Root), maxLongSide: 0);
        byte topRight = Pixel(rendered, rendered.PixelWidth - 1, 0);
        Assert.True(topRight < 120,
            "la orientación EXIF debe aplicarse antes de recortar: el lado derecho de la foto girada es oscuro");
    }

    [Fact]
    public void Remove_DeletesOnlyTheCoverFiles()
    {
        using var tmp = new TempDir();
        string photo = Path.Combine(tmp.Root, "foto.jpg");
        Synthetic.WriteJpeg(photo, 400, 300, orientation: 1, taken: null);
        CollectionCover.Save(tmp.Root, photo, new CoverCrop(0, 0, 1, 0.8333333), 640, 400);

        CollectionCover.Remove(tmp.Root);

        Assert.False(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
        Assert.True(File.Exists(photo));
        Assert.Null(CollectionCover.Read(tmp.Root));
    }

    private static byte Pixel(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0];
    }
}
