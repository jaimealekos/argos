using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.App.Printing;
using Argos.Core.Printing;
using AppPrinting = Argos.App.Printing.Printing;
using Xunit;

namespace Argos.App.Tests.Printing;

/// <summary>Parte de impresión comprobable sin una cola real.</summary>
public class PrintingTests
{
    private static readonly PrintOption[] Media =
    [
        new("ns0000:FourBySix", "4 x 6 pulg.", 101.6, 152.4),
        new("psk:ISOA4", "A4", 210, 297),
        new("ns0000:TenByFifteen", "10 x 15 cm", 100, 150),
    ];

    [Fact]
    public void PickPrefersTheDisplayNameAndThenTheKey()
    {
        PrintOption? byDisplay = AppPrinting.Pick(Media, "A4");
        Assert.Equal("psk:ISOA4", byDisplay!.Key);

        PrintOption? byKey = AppPrinting.Pick(Media, "FourBySix");
        Assert.Equal("4 x 6 pulg.", byKey!.Display);
    }

    [Fact]
    public void BestMediaMatchesTheShapeRatherThanTheName()
    {
        PrintOption? tenByFifteen = AppPrinting.BestMedia(
            new PrinterCaps { Queue = "Prueba", MediaSizes = Media },
            new PrintSize(15, 10, "15 × 10 cm"));
        Assert.Equal("ns0000:TenByFifteen", tenByFifteen!.Key);

        PrintOption? a4 = AppPrinting.BestMedia(
            new PrinterCaps { Queue = "Prueba", MediaSizes = Media },
            new PrintSize(21, 29.7, "21 × 29.7 cm (A4)"));
        Assert.Equal("psk:ISOA4", a4!.Key);
    }

    [Fact]
    public void DryRunWithoutARealQueueExplainsTheFailureInsteadOfThrowing()
    {
        PreparedPrint prepared = new(Solid(20, 20), PrintPrep.Sizes[0], 300, 20, 20);
        var job = new PrintJob("Argos no existe " + Guid.NewGuid().ToString("N"),
            null, null, null, null, Borderless: false, Landscape: true, Copies: 1, ProfilePath: null);

        string report = AppPrinting.DryRun(prepared, job);

        Assert.Contains("falló", report, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(job.Queue, report);
    }

    private static BitmapSource Solid(int width, int height)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
            pixels[i + 3] = 255;

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
