using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Argos.Core.Export;
using Argos.Core.Tests.Imaging;
using Xunit;

namespace Argos.Core.Tests.Export;

public class JpegExporterTests
{
    [Fact]
    public async Task ExportResizesAndNamesPhotosWithFolderPrefix()
    {
        using var tmp = ExportTemp.Create();
        var ids = new List<long>();
        for (int index = 1; index <= 3; index++)
            ids.Add(tmp.AddPhoto($"Carpeta/foto{index}.jpg", width: 4000, height: 3000));

        string output = NewOutputDir();
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                ids, new JpegExportOptions(output, MaxLongSide: 1000), null, CancellationToken.None);

            Assert.Equal(3, result.Written);
            Assert.Equal(0, result.Failed);
            for (int index = 1; index <= 3; index++)
            {
                string path = Path.Combine(output, $"Carpeta_foto{index}.jpg");
                Assert.True(File.Exists(path), $"Falta {path}");
                BitmapSource decoded = Synthetic.Decode(File.ReadAllBytes(path));
                Assert.Equal(1000, decoded.PixelWidth);
                Assert.Equal(750, decoded.PixelHeight);
            }
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task SecondExportToSameTargetAddsSuffixAndKeepsFirst()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 200, height: 150);

        string output = NewOutputDir();
        try
        {
            var exporter = new JpegExporter(tmp.Session);
            var options = new JpegExportOptions(output);

            await exporter.ExportAsync(new long[] { id }, options, null, CancellationToken.None);
            ExportResult second = await exporter.ExportAsync(new long[] { id }, options, null, CancellationToken.None);

            Assert.Equal(1, second.Written);
            Assert.True(File.Exists(Path.Combine(output, "Carpeta_foto.jpg")));
            Assert.True(File.Exists(Path.Combine(output, "Carpeta_foto (2).jpg")));
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task TargetInsideCollectionIsRejectedUnlessUnderArgos()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 200, height: 150);
        var exporter = new JpegExporter(tmp.Session);

        string outside = Path.Combine(tmp.Root, "Exportes");
        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(
            new long[] { id }, new JpegExportOptions(outside), null, CancellationToken.None));

        string allowed = Path.Combine(tmp.Root, "_argos", "exportes");
        ExportResult result = await exporter.ExportAsync(
            new long[] { id }, new JpegExportOptions(allowed), null, CancellationToken.None);
        Assert.Equal(1, result.Written);
    }

    [Fact]
    public async Task WriteXmpCreatesSidecarNextToExportedJpeg()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 200, height: 150);

        string output = NewOutputDir();
        try
        {
            var options = new JpegExportOptions(output, MaxLongSide: 100, Names: NamePattern.Original, WriteXmp: true);
            await new JpegExporter(tmp.Session).ExportAsync(new long[] { id }, options, null, CancellationToken.None);

            string sidecar = Path.Combine(output, "foto.jpg.xmp");
            Assert.True(File.Exists(sidecar));
            _ = XDocument.Load(sidecar);
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task UnreadablePhotoIsCountedAsFailedAndExportContinues()
    {
        using var tmp = ExportTemp.Create();
        long good = tmp.AddPhoto("Carpeta/buena.jpg", width: 200, height: 150);
        long bad = tmp.AddPhoto("Carpeta/mala.jpg", width: 200, height: 150);
        File.Delete(tmp.PathOf("Carpeta/mala.jpg"));

        string output = NewOutputDir();
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                new long[] { bad, good }, new JpegExportOptions(output), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            Assert.Equal(1, result.Failed);
            Assert.Single(result.Errors);
            Assert.True(File.Exists(Path.Combine(output, "Carpeta_buena.jpg")));
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task UserRotationIsAppliedToExportedJpeg()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 200, height: 150);
        tmp.Session.Db.Catalog.SetUserRotation(new long[] { id }, 90);

        string output = NewOutputDir();
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                new long[] { id }, new JpegExportOptions(output), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            BitmapSource decoded = Synthetic.Decode(File.ReadAllBytes(Path.Combine(output, "Carpeta_foto.jpg")));
            Assert.Equal(150, decoded.PixelWidth);
            Assert.Equal(200, decoded.PixelHeight);
        }
        finally
        {
            Delete(output);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public async Task ExifOrientationIsAppliedToExportedJpeg(int orientation)
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/girada.jpg", width: 200, height: 150, orientation: orientation);

        string output = NewOutputDir();
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                new long[] { id }, new JpegExportOptions(output), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            BitmapSource decoded = Synthetic.Decode(File.ReadAllBytes(Path.Combine(output, "Carpeta_girada.jpg")));
            Assert.Equal(150, decoded.PixelWidth);
            Assert.Equal(200, decoded.PixelHeight);
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task NonJpegExtensionBecomesJpgInExportedName()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.png", width: 200, height: 150);

        string output = NewOutputDir();
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                new long[] { id }, new JpegExportOptions(output), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            Assert.True(File.Exists(Path.Combine(output, "Carpeta_foto.jpg")));
        }
        finally
        {
            Delete(output);
        }
    }

    [Fact]
    public async Task EmptyBatchReturnsResultAndCreatesTargetDirectory()
    {
        using var tmp = ExportTemp.Create();
        string output = Path.Combine(Path.GetTempPath(), "argos-export-empty-" + Guid.NewGuid().ToString("N"));
        try
        {
            ExportResult result = await new JpegExporter(tmp.Session).ExportAsync(
                Array.Empty<long>(), new JpegExportOptions(output), null, CancellationToken.None);

            Assert.Equal(0, result.Written);
            Assert.Equal(0, result.Failed);
            Assert.True(Directory.Exists(output));
        }
        finally
        {
            Delete(output);
        }
    }

    internal static string NewOutputDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "argos-export-out-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    internal static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
    }
}
