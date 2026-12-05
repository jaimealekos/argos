using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Dates;
using Argos.Core.Imaging;
using Argos.Core.Model;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Argos.Core.Export;

/// <summary>Álbum en PDF: portada y una foto por página (A4 apaisado), con pie de fecha, personas y nota.</summary>
public sealed class AlbumPdf
{
    private const double Margin = 36;
    private const double FooterHeight = 56;
    private const double FooterBaselineOffset = 18;
    private const double CoverTitleOffset = 70;
    private const double CoverTitleHeight = 60;
    private const double CoverSubtitleOffset = 5;
    private const double CoverSubtitleHeight = 40;
    private const double TitleFontSize = 34;
    private const double SubtitleFontSize = 18;
    private const double FooterFontSize = 12;
    private const string FontFamily = "Arial";
    private const string Ellipsis = "…";

    private readonly CollectionSession _session;

    /// <summary>Crea el álbum sobre una colección abierta.</summary>
    public AlbumPdf(CollectionSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Genera el PDF (portada + una página por foto).</summary>
    public async Task<ExportResult> CreateAsync(IReadOnlyList<long> photoIds, AlbumOptions o,
        IProgress<ExportProgress>? p, CancellationToken ct)
    {
        if (o is null)
            throw new ArgumentNullException(nameof(o));

        ExportSupport.EnsureAllowedDestination(_session, o.PdfPath);
        ExportSupport.EnsurePdfFonts();

        return await Task.Run(() =>
        {
            string target = ExportSupport.PreparePdfTarget(o.PdfPath);
            var errors = new List<string>();
            if (photoIds.Count == 0)
                return new ExportResult(0, 0, errors, target);

            using var document = new PdfDocument();
            var catalog = _session.Db.Catalog;
            var titleFont = new XFont(FontFamily, TitleFontSize, XFontStyleEx.Bold);
            var subtitleFont = new XFont(FontFamily, SubtitleFontSize, XFontStyleEx.Regular);
            var footerFont = new XFont(FontFamily, FooterFontSize, XFontStyleEx.Regular);

            DrawCover(document, o, titleFont, subtitleFont);

            int written = 0;
            int failed = 0;

            for (int index = 0; index < photoIds.Count; index++)
            {
                ExportSupport.ThrowIfCancelled(ct);
                try
                {
                    Photo photo = catalog.GetPhoto(photoIds[index])
                        ?? throw new InvalidOperationException($"No existe la foto {photoIds[index]}.");

                    string absolute = ExportSupport.AbsolutePath(_session, photo.RelPath);
                    BitmapSource bitmap = ImageLoader.Load(absolute, ExportSupport.AlbumMaxLongSide, photo.UserRotation);
                    byte[] jpeg = ExportSupport.EncodeJpeg(bitmap, ExportSupport.AlbumJpegQuality);

                    PdfPage page = AddLandscapePage(document);
                    using (XGraphics graphics = XGraphics.FromPdfPage(page))
                    {
                        DrawPhoto(graphics, page, jpeg);
                        DrawFooter(graphics, page, o, photo, footerFont);
                    }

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

            document.Save(target);
            return new ExportResult(written, failed, errors, target);
        }, ct);
    }

    private static void DrawCover(PdfDocument document, AlbumOptions o, XFont titleFont, XFont subtitleFont)
    {
        PdfPage cover = AddLandscapePage(document);
        using XGraphics graphics = XGraphics.FromPdfPage(cover);
        double centerY = cover.Height.Point / 2;

        graphics.DrawString(o.Title, titleFont, XBrushes.Black,
            new XRect(Margin, centerY - CoverTitleOffset, cover.Width.Point - 2 * Margin, CoverTitleHeight),
            XStringFormats.Center);
        if (!string.IsNullOrWhiteSpace(o.Subtitle))
        {
            graphics.DrawString(o.Subtitle, subtitleFont, XBrushes.Black,
                new XRect(Margin, centerY + CoverSubtitleOffset, cover.Width.Point - 2 * Margin, CoverSubtitleHeight),
                XStringFormats.Center);
        }
    }

    private static PdfPage AddLandscapePage(PdfDocument document)
    {
        PdfPage page = document.AddPage();
        page.Size = PageSize.A4;
        page.Orientation = PageOrientation.Landscape;
        return page;
    }

    private static void DrawPhoto(XGraphics graphics, PdfPage page, byte[] jpeg)
    {
        var box = new XRect(Margin, Margin, page.Width.Point - 2 * Margin, page.Height.Point - 2 * Margin - FooterHeight);
        using var stream = new MemoryStream(jpeg, writable: false);
        using XImage image = XImage.FromStream(stream);
        double scale = Math.Min(box.Width / image.PointWidth, box.Height / image.PointHeight);
        double width = image.PointWidth * scale;
        double height = image.PointHeight * scale;
        graphics.DrawImage(image,
            box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    private void DrawFooter(XGraphics graphics, PdfPage page, AlbumOptions o, Photo photo, XFont font)
    {
        var parts = new List<string>();
        string date = DateText(photo.Taken);
        if (date.Length > 0)
            parts.Add(date);

        if (o.CaptionsWithPeople)
        {
            string people = PeopleText(photo.Id);
            if (people.Length > 0)
                parts.Add(people);
        }

        if (o.IncludeNotes && !string.IsNullOrWhiteSpace(photo.Note))
            parts.Add(photo.Note);

        if (parts.Count == 0)
            return;

        double maxWidth = page.Width.Point - 2 * Margin;
        string text = FitToWidth(graphics, string.Join("  ·  ", parts), font, maxWidth);

        graphics.DrawString(text, font, XBrushes.Black,
            new XRect(Margin, page.Height.Point - Margin - FooterBaselineOffset, maxWidth, FooterHeight),
            XStringFormats.TopLeft);
    }

    /// <summary>Recorta el texto con puntos suspensivos si no cabe en el ancho del pie.</summary>
    private static string FitToWidth(XGraphics graphics, string text, XFont font, double maxWidth)
    {
        if (graphics.MeasureString(text, font).Width <= maxWidth)
            return text;

        int length = text.Length;
        while (length > 0 && graphics.MeasureString(text[..length] + Ellipsis, font).Width > maxWidth)
            length--;

        return text[..length] + Ellipsis;
    }

    private string PeopleText(long photoId)
    {
        var names = new List<string>();
        foreach ((string name, _) in ExportSupport.ConfirmedPeople(_session, photoId))
        {
            if (!names.Contains(name))
                names.Add(name);
        }
        return string.Join(", ", names);
    }

    private static string DateText(string? taken)
    {
        if (EffectiveDate.FromTaken(taken) is not { } date)
            return string.Empty;
        if (date.Precision == DatePrecision.Year)
            return date.Year.ToString("D4", CultureInfo.InvariantCulture);
        return EffectiveDate.TryParseTaken(taken, out DateTime parsed)
            ? parsed.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
            : string.Empty;
    }
}
