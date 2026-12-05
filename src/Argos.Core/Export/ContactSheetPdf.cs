using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Argos.Core.Export;

/// <summary>
/// Hoja de contactos en PDF (A4 vertical): título, rejilla de miniaturas con pie
/// (nombre y valoración) y número de página.
/// </summary>
public sealed class ContactSheetPdf
{
    private const double Margin = 36;
    private const double TitleHeight = 48;
    private const double CellPadding = 3;
    private const double CaptionHeight = 14;
    private const double TitleFontSize = 22;
    private const double CaptionFontSize = 8;

    /// <summary>Filas fijas por página: la altura de la celda se reparte entre ellas.</summary>
    private const int RowsPerPage = 6;

    private const string FontFamily = "Arial";

    private readonly CollectionSession _session;

    /// <summary>Crea la hoja de contactos sobre una colección abierta.</summary>
    public ContactSheetPdf(CollectionSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Genera el PDF con las fotos indicadas, en el orden dado.</summary>
    public async Task<ExportResult> CreateAsync(IReadOnlyList<long> photoIds, ContactSheetOptions o,
        IProgress<ExportProgress>? p, CancellationToken ct)
    {
        if (o is null)
            throw new ArgumentNullException(nameof(o));
        if (o.Columns < 1)
            throw new ArgumentOutOfRangeException(nameof(o.Columns), o.Columns, "La hoja necesita al menos una columna.");

        ExportSupport.EnsureAllowedDestination(_session, o.PdfPath);
        ExportSupport.EnsurePdfFonts();

        return await Task.Run(() =>
        {
            string target = ExportSupport.PreparePdfTarget(o.PdfPath);
            var errors = new List<string>();
            if (photoIds.Count == 0)
                return new ExportResult(0, 0, errors, target);

            using var document = new PdfDocument();
            var thumbs = new ThumbnailService(_session.Thumbs);
            var catalog = _session.Db.Catalog;
            var titleFont = new XFont(FontFamily, TitleFontSize, XFontStyleEx.Bold);
            var captionFont = new XFont(FontFamily, CaptionFontSize, XFontStyleEx.Regular);

            int written = 0;
            int failed = 0;
            int placed = 0;
            int pageNumber = 0;
            int perPage = o.Columns * RowsPerPage;

            PdfPage? page = null;
            XGraphics? graphics = null;
            try
            {
                for (int index = 0; index < photoIds.Count; index++)
                {
                    ExportSupport.ThrowIfCancelled(ct);
                    try
                    {
                        Photo photo = catalog.GetPhoto(photoIds[index])
                            ?? throw new InvalidOperationException($"No existe la foto {photoIds[index]}.");
                        byte[] jpeg = Thumbnail(photo, thumbs, ExportSupport.AbsolutePath(_session, photo.RelPath));

                        int slot = placed % perPage;
                        if (slot == 0)
                        {
                            graphics?.Dispose();
                            page = document.AddPage();
                            page.Size = PageSize.A4;
                            page.Orientation = PageOrientation.Portrait;
                            graphics = XGraphics.FromPdfPage(page);
                            pageNumber++;
                            DrawTitle(graphics, page, o, titleFont);
                            DrawPageNumber(graphics, page, pageNumber, captionFont);
                        }

                        DrawCell(graphics!, page!, o, slot, jpeg, photo, captionFont);
                        placed++;
                        written++;
                        ExportSupport.Report(p, index + 1, photoIds.Count, photo.FileName);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        errors.Add($"{photoIds[index]}: {ex.Message}");
                        ExportSupport.Report(p, index + 1, photoIds.Count, null);
                    }
                }
            }
            finally
            {
                graphics?.Dispose();
            }

            document.Save(target);
            return new ExportResult(written, failed, errors, target);
        }, ct);
    }

    /// <summary>Miniatura JPEG con la rotación de usuario aplicada; si no hay, usa la caché.</summary>
    private static byte[] Thumbnail(Photo photo, ThumbnailService thumbs, string absolutePath)
    {
        if (photo.UserRotation == 0)
            return thumbs.GetOrCreate(photo.Id, absolutePath, photo.MtimeUtc);

        return ExportSupport.EncodeJpeg(
            ImageLoader.Load(absolutePath, ThumbnailService.LongSide, photo.UserRotation),
            ThumbnailService.JpegQuality);
    }

    private static void DrawTitle(XGraphics graphics, PdfPage page, ContactSheetOptions o, XFont font)
    {
        graphics.DrawString(o.Title, font, XBrushes.Black,
            new XRect(Margin, Margin, page.Width.Point - 2 * Margin, TitleHeight), XStringFormats.TopLeft);
    }

    private static void DrawCell(XGraphics graphics, PdfPage page, ContactSheetOptions o, int slot, byte[] jpeg,
        Photo photo, XFont captionFont)
    {
        double usableWidth = page.Width.Point - 2 * Margin;
        double gridTop = Margin + TitleHeight;
        double gridBottom = page.Height.Point - Margin;
        double cellWidth = usableWidth / o.Columns;
        double cellHeight = (gridBottom - gridTop) / RowsPerPage;

        int column = slot % o.Columns;
        int row = slot / o.Columns;
        double cellX = Margin + column * cellWidth;
        double cellY = gridTop + row * cellHeight;

        double captionHeight = o.Captions ? CaptionHeight : 0;
        var box = new XRect(cellX + CellPadding, cellY + CellPadding, cellWidth - 2 * CellPadding,
            cellHeight - 2 * CellPadding - captionHeight);

        using var stream = new MemoryStream(jpeg, writable: false);
        using XImage image = XImage.FromStream(stream);
        double scale = Math.Min(box.Width / image.PointWidth, box.Height / image.PointHeight);
        double width = image.PointWidth * scale;
        double height = image.PointHeight * scale;
        graphics.DrawImage(image, box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);

        if (!o.Captions)
            return;

        string caption = photo.FileName + "  " + ExportSupport.RatingText(photo.Rating);
        graphics.DrawString(caption, captionFont, XBrushes.Black,
            new XRect(cellX + CellPadding, cellY + cellHeight - captionHeight, cellWidth - 2 * CellPadding, captionHeight),
            XStringFormats.TopLeft);
    }

    private static void DrawPageNumber(XGraphics graphics, PdfPage page, int number, XFont font)
    {
        graphics.DrawString($"Página {number}", font, XBrushes.Gray,
            new XRect(0, page.Height.Point - Margin, page.Width.Point, Margin), XStringFormats.Center);
    }
}
