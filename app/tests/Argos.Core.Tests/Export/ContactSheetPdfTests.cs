using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Argos.Core.Export;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Argos.Core.Tests.Export;

public class ContactSheetPdfTests
{
    [Fact]
    public async Task FortyPhotosInSixColumnsProduceTwoPages()
    {
        using var tmp = ExportTemp.Create();
        var ids = new List<long>();
        for (int index = 1; index <= 40; index++)
            ids.Add(tmp.AddPhoto($"Carpeta/foto{index:D3}.jpg", width: 60, height: 45));

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            ExportResult result = await new ContactSheetPdf(tmp.Session).CreateAsync(
                ids, new ContactSheetOptions(pdf, "Contactos"), null, CancellationToken.None);

            Assert.Equal(40, result.Written);
            AssertPdfStartsWithSignature(pdf);
            using PdfDocument document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            Assert.Equal(2, document.PageCount);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task ColumnsLessThanOneThrows()
    {
        using var tmp = ExportTemp.Create();
        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new ContactSheetPdf(tmp.Session).CreateAsync(
                Array.Empty<long>(), new ContactSheetOptions(pdf, "Contactos", Columns: 0), null, CancellationToken.None));
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task CaptionsFalseStillProducesPdf()
    {
        using var tmp = ExportTemp.Create();
        var ids = new List<long>();
        for (int index = 1; index <= 3; index++)
            ids.Add(tmp.AddPhoto($"Carpeta/foto{index}.jpg", width: 60, height: 45));

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            ExportResult result = await new ContactSheetPdf(tmp.Session).CreateAsync(
                ids, new ContactSheetOptions(pdf, "Contactos", Captions: false), null, CancellationToken.None);

            Assert.Equal(3, result.Written);
            AssertPdfStartsWithSignature(pdf);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task RotatedThumbnailStillProducesPdf()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 60, height: 45);
        tmp.Session.Db.Catalog.SetUserRotation(new long[] { id }, 90);

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            ExportResult result = await new ContactSheetPdf(tmp.Session).CreateAsync(
                new long[] { id }, new ContactSheetOptions(pdf, "Contactos"), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            AssertPdfStartsWithSignature(pdf);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task EmptyBatchReturnsResultAndCreatesTargetDirectory()
    {
        using var tmp = ExportTemp.Create();
        string output = Path.Combine(Path.GetTempPath(), "argos-contact-empty-" + Guid.NewGuid().ToString("N"));
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            ExportResult result = await new ContactSheetPdf(tmp.Session).CreateAsync(
                Array.Empty<long>(), new ContactSheetOptions(pdf, "Contactos"), null, CancellationToken.None);

            Assert.Equal(0, result.Written);
            Assert.True(Directory.Exists(output));
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task SecondPdfToSamePathIsNotOverwritten()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 60, height: 45);

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "contactos.pdf");
            var sheet = new ContactSheetPdf(tmp.Session);
            var options = new ContactSheetOptions(pdf, "Contactos");
            await sheet.CreateAsync(new long[] { id }, options, null, CancellationToken.None);
            ExportResult second = await sheet.CreateAsync(new long[] { id }, options, null, CancellationToken.None);

            Assert.True(File.Exists(pdf));
            Assert.True(File.Exists(Path.Combine(output, "contactos (2).pdf")));
            Assert.EndsWith("contactos (2).pdf", second.TargetPath);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    internal static void AssertPdfStartsWithSignature(string path)
    {
        byte[] head = new byte[4];
        using (FileStream stream = File.OpenRead(path))
            stream.ReadExactly(head, 0, head.Length);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(head));
    }
}
