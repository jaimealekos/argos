using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Model;
using Argos.Core.Negatives;

namespace Argos.App.Printing;

/// <summary>
/// Hoja de contactos de un carrete (propuesta 32): A4 vertical con cabecera y una rejilla de
/// miniaturas numeradas a seis columnas. Tantos pliegos como hagan falta.
/// </summary>
public static class ContactSheet
{
    /// <summary>Ancho de A4 vertical en unidades de 96 ppp.</summary>
    public const double PageWidth = 794;

    /// <summary>Alto de A4 vertical en unidades de 96 ppp.</summary>
    public const double PageHeight = 1123;

    private const double Margin = 48;
    private const int Columns = 6;
    private const double Gap = 8;
    private const double HeaderHeight = 138;
    private const double ContinuationHeader = 32;
    private const double LabelHeight = 13;
    private const double CellWidth = (PageWidth - Margin * 2 - Gap * (Columns - 1)) / Columns;
    private const double ImageHeight = 84;
    private const double CellHeight = ImageHeight + LabelHeight + Gap;
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly FontFamily DisplayFont = new("Segoe UI Semibold");

    /// <summary>Construye el documento; las imágenes llegan ya orientadas y congeladas.</summary>
    public static FixedDocument Build(
        RollLink roll, IReadOnlyList<Photo> photos, IReadOnlyList<BitmapSource?> images)
    {
        ArgumentNullException.ThrowIfNull(roll);
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(images);
        if (photos.Count != images.Count)
            throw new ArgumentException("Cada foto necesita su imagen (o null).", nameof(images));

        int firstRows = RowsFor(HeaderHeight);
        int nextRows = RowsFor(ContinuationHeader);
        int index = 0;
        int pageNumber = 1;
        var document = new FixedDocument();
        document.DocumentPaginator.PageSize = new Size(PageWidth, PageHeight);

        while (index < photos.Count || pageNumber == 1)
        {
            bool first = pageNumber == 1;
            int rows = first ? firstRows : nextRows;
            FixedPage page = new()
            {
                Width = PageWidth,
                Height = PageHeight,
                Background = Brushes.White,
            };

            double top = Margin;
            if (first)
                top = AddHeader(page, roll);

            int perPage = rows * Columns;
            for (int slot = 0; slot < perPage && index < photos.Count; slot++, index++)
            {
                int column = slot % Columns;
                int row = slot / Columns;
                double left = Margin + column * (CellWidth + Gap);
                double y = top + row * CellHeight;
                AddThumbnail(page, photos[index], images[index], index + 1, left, y);
            }

            AddFooter(page, pageNumber, roll.Code);
            var content = new PageContent { Child = page };
            document.Pages.Add(content);
            pageNumber++;
        }

        return document;
    }

    private static double AddHeader(FixedPage page, RollLink roll)
    {
        var code = new TextBlock
        {
            Text = roll.Code,
            FontFamily = DisplayFont,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.Black,
        };
        Place(page, code, Margin, Margin - 6);

        string? exposures = roll.Exposures.Length > 0 ? $"{roll.Exposures.Trim()} exposiciones" : null;
        string sub = Join(roll.Film, roll.Camera, roll.Format, exposures);
        var subtitle = new TextBlock
        {
            Text = sub,
            FontFamily = DisplayFont,
            FontSize = 12,
            Foreground = Brushes.DimGray,
        };
        Place(page, subtitle, Margin, Margin + 36);

        string dates = Join(
            roll.Loaded.Length > 0 ? $"Cargado: {roll.Loaded}" : null,
            roll.Finished.Length > 0 ? $"Terminado: {roll.Finished}" : null,
            roll.Developed.Length > 0 ? $"Revelado: {roll.Developed}" : null);
        var dateLine = new TextBlock
        {
            Text = dates,
            FontFamily = MonoFont,
            FontSize = 9.5,
            Foreground = Brushes.DimGray,
        };
        Place(page, dateLine, Margin, Margin + 54);

        string lab = Join(
            roll.Lab.Length > 0 ? $"Laboratorio: {roll.Lab}" : null,
            roll.Developer.Length > 0 ? $"Revelador: {roll.Developer}" : null);
        var labLine = new TextBlock
        {
            Text = lab,
            FontFamily = MonoFont,
            FontSize = 9.5,
            Foreground = Brushes.DimGray,
        };
        Place(page, labLine, Margin, Margin + 69);

        var notes = new TextBlock
        {
            Text = roll.Notes,
            FontFamily = DisplayFont,
            FontSize = 9.5,
            Foreground = Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 13,
            MaxHeight = 39,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        notes.Width = PageWidth - Margin * 2;
        Place(page, notes, Margin, Margin + 84);

        var rule = new Border
        {
            Width = PageWidth - Margin * 2,
            Height = 1,
            Background = Brushes.Black,
        };
        Place(page, rule, Margin, Margin + HeaderHeight - 12);
        return Margin + HeaderHeight;
    }

    private static void AddThumbnail(
        FixedPage page, Photo photo, BitmapSource? image, int number, double left, double top)
    {
        var frame = new Border
        {
            Width = CellWidth,
            Height = ImageHeight,
            BorderBrush = Brushes.Silver,
            BorderThickness = new Thickness(0.5),
            Background = Brushes.WhiteSmoke,
        };
        if (image is not null)
        {
            var view = new Image { Source = image, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            frame.Child = view;
        }
        else
        {
            frame.Child = new TextBlock
            {
                Text = "sin imagen",
                FontFamily = MonoFont,
                FontSize = 8,
                Foreground = Brushes.Gray,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        Place(page, frame, left, top);

        var label = new TextBlock
        {
            Text = number.ToString(CultureInfo.InvariantCulture),
            FontFamily = MonoFont,
            FontSize = 7,
            Foreground = Brushes.Black,
            TextAlignment = TextAlignment.Center,
            Width = CellWidth,
        };
        Place(page, label, left, top + ImageHeight + 2);
    }

    private static void AddFooter(FixedPage page, int number, string code)
    {
        var footer = new TextBlock
        {
            Text = $"{code} · página {number.ToString(CultureInfo.InvariantCulture)}",
            FontFamily = MonoFont,
            FontSize = 7,
            Foreground = Brushes.Gray,
        };
        Place(page, footer, Margin, PageHeight - Margin + 20);
    }

    private static int RowsFor(double headerHeight) =>
        Math.Max(1, (int)Math.Floor((PageHeight - Margin * 2 - headerHeight) / CellHeight));

    private static void Place(FixedPage page, UIElement element, double left, double top)
    {
        FixedPage.SetLeft(element, left);
        FixedPage.SetTop(element, top);
        page.Children.Add(element);
    }

    private static string Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
}
