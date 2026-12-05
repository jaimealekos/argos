using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Argos.Core.Export;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Argos.Core.Tests.Export;

public class AlbumPdfTests
{
    [Fact]
    public async Task ThreePhotosProduceCoverPlusOnePageEach()
    {
        using var tmp = ExportTemp.Create();
        var ids = new List<long>();
        for (int index = 1; index <= 3; index++)
            ids.Add(tmp.AddPhoto($"Carpeta/foto{index}.jpg", width: 1200, height: 900, taken: "1990-07-04T10:00:00"));

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "album.pdf");
            ExportResult result = await new AlbumPdf(tmp.Session).CreateAsync(
                ids, new AlbumOptions(pdf, "Álbum familiar", "Verano de 1990"), null, CancellationToken.None);

            Assert.Equal(3, result.Written);
            ContactSheetPdfTests.AssertPdfStartsWithSignature(pdf);
            using PdfDocument document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            Assert.Equal(4, document.PageCount);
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
        string output = Path.Combine(Path.GetTempPath(), "argos-album-empty-" + Guid.NewGuid().ToString("N"));
        try
        {
            string pdf = Path.Combine(output, "album.pdf");
            ExportResult result = await new AlbumPdf(tmp.Session).CreateAsync(
                Array.Empty<long>(), new AlbumOptions(pdf, "Álbum", null), null, CancellationToken.None);

            Assert.Equal(0, result.Written);
            Assert.True(Directory.Exists(output));
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task SecondAlbumToSamePathIsNotOverwritten()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 120, height: 90);

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "album.pdf");
            var album = new AlbumPdf(tmp.Session);
            var options = new AlbumOptions(pdf, "Álbum", null);
            await album.CreateAsync(new long[] { id }, options, null, CancellationToken.None);
            ExportResult second = await album.CreateAsync(new long[] { id }, options, null, CancellationToken.None);

            Assert.True(File.Exists(pdf));
            Assert.True(File.Exists(Path.Combine(output, "album (2).pdf")));
            Assert.EndsWith("album (2).pdf", second.TargetPath);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }

    [Fact]
    public async Task LongNoteIsFittedInFooter()
    {
        using var tmp = ExportTemp.Create();
        long id = tmp.AddPhoto("Carpeta/foto.jpg", width: 120, height: 90);
        tmp.Session.Db.Catalog.SetPhotoNote(id, new string('x', 400));

        string output = JpegExporterTests.NewOutputDir();
        try
        {
            string pdf = Path.Combine(output, "album.pdf");
            ExportResult result = await new AlbumPdf(tmp.Session).CreateAsync(
                new long[] { id }, new AlbumOptions(pdf, "Álbum", null), null, CancellationToken.None);

            Assert.Equal(1, result.Written);
            ContactSheetPdfTests.AssertPdfStartsWithSignature(pdf);
        }
        finally
        {
            JpegExporterTests.Delete(output);
        }
    }
}
