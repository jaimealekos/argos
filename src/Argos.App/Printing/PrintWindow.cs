using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Printing;
using Argos.Core.Storage;

namespace Argos.App.Printing;

/// <summary>
/// Pantalla de impresión: el papel a la izquierda y a la derecha la impresora y los ajustes que
/// deciden si la foto sale bien. Todas las listas salen de PrintCapabilities de la propia cola.
/// </summary>
internal static class PrintWindow
{
    private const double SheetBox = 320;

    /// <summary>Muestra la impresión. Devuelve si el usuario volvió al asistente.</summary>
    public static PrintOutcome Show(Window? owner, PreparedPrint prepared, PrintPhotoInfo photo)
    {
        Window window = PrintWindows.MakeWindow("Imprimir", owner);
        PrintSize size = prepared.Size;
        BitmapSource sheet = prepared.Sheet;

        double shrink = Math.Min(SheetBox / sheet.PixelWidth, SheetBox / sheet.PixelHeight);
        var image = new Image
        {
            Source = sheet,
            Width = Math.Max(1, Math.Round(sheet.PixelWidth * shrink)),
            Height = Math.Max(1, Math.Round(sheet.PixelHeight * shrink)),
            Stretch = Stretch.Fill,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        Brush fieldBorder = PrintTheme.Brush("Argos.Brush.StrokeControl", Brushes.Gray);
        var left = new StackPanel { Width = SheetBox };
        var sheetBox = new Border
        {
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
            Child = image,
        };
        sheetBox.MouseEnter += (_, _) => sheetBox.BorderBrush = PrintTheme.Brush("Argos.Brush.Accent", Brushes.SteelBlue);
        sheetBox.MouseLeave += (_, _) => sheetBox.BorderBrush = fieldBorder;
        sheetBox.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            SheetFullScreenWindow.ShowPrepared(window, sheet);
        };
        left.Children.Add(sheetBox);

        TextBlock facts = PrintWindows.Label(
            $"{size.Name}   ·   {sheet.PixelWidth} × {sheet.PixelHeight} px   ·   {prepared.Dpi} dpi");
        facts.Margin = new Thickness(0, 14, 0, 0);
        facts.TextWrapping = TextWrapping.Wrap;
        facts.MaxWidth = SheetBox;
        left.Children.Add(facts);

        bool enlarged = prepared.Enlargement > 1.005;
        TextBlock note = PrintWindows.Label(
            enlarged
                ? $"Ampliado {prepared.Enlargement.ToString("0.00", CultureInfo.InvariantCulture)}× desde un marco de " +
                  $"{prepared.FrameW} × {prepared.FrameH} px."
                : $"Desde un marco de {prepared.FrameW} × {prepared.FrameH} px, con resolución de sobra.",
            enlarged ? "Argos.Brush.Warning" : "Argos.Brush.TextSecondary",
            "Argos.Text.Caption");
        note.Margin = new Thickness(0, 4, 0, 0);
        note.TextWrapping = TextWrapping.Wrap;
        note.MaxWidth = SheetBox;
        left.Children.Add(note);

        TextBlock zoomHint = PrintWindows.Label("Haz clic para ver el papel a pantalla completa.",
            "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        zoomHint.Margin = new Thickness(0, 6, 0, 0);
        zoomHint.TextWrapping = TextWrapping.Wrap;
        zoomHint.MaxWidth = SheetBox;
        left.Children.Add(zoomHint);

        var grid = new Grid { Margin = new Thickness(24, 0, 0, 0), Width = 392 };
        for (int i = 0; i < 10; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        static ComboBox Drop() => new()
        {
            Margin = new Thickness(0, 3, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        ComboBox printers = Drop(), media = Drop(), types = Drop(), quality = Drop(), bins = Drop(), colour = Drop();

        TextBox copies = PrintWindows.Field("1");
        copies.MinWidth = 64;
        copies.HorizontalAlignment = HorizontalAlignment.Left;

        var landscape = new RadioButton
        {
            Content = "Apaisado",
            GroupName = "orient",
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var portrait = new RadioButton
        {
            Content = "Vertical",
            GroupName = "orient",
            Margin = new Thickness(16, 0, 0, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        landscape.IsChecked = size.Landscape;
        portrait.IsChecked = !size.Landscape;
        var orient = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        orient.Children.Add(landscape);
        orient.Children.Add(portrait);

        var borderless = new CheckBox
        {
            Content = "Sin márgenes",
            IsChecked = true,
            Margin = new Thickness(0, 6, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        PrintWindows.AddRow(grid, 0, "Impresora", printers, null);
        PrintWindows.AddRow(grid, 1, "Copias", copies, null);
        PrintWindows.AddRow(grid, 2, "Orientación", orient, null);
        PrintWindows.AddRow(grid, 3, "Tamaño del papel", media, null);
        PrintWindows.AddRow(grid, 4, "Tipo de papel", types, null);
        PrintWindows.AddRow(grid, 5, "Calidad", quality, null);
        PrintWindows.AddRow(grid, 6, "Bandeja", bins, null);
        Grid.SetRow(borderless, 7);
        Grid.SetColumn(borderless, 1);
        grid.Children.Add(borderless);
        PrintWindows.AddRow(grid, 8, "Color", colour, null);

        TextBlock colourHint = PrintWindows.Label("", "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        colourHint.TextWrapping = TextWrapping.Wrap;
        colourHint.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(colourHint, 9);
        Grid.SetColumn(colourHint, 1);
        grid.Children.Add(colourHint);

        PrinterCaps? caps = null;
        string[] profiles = [];
        const string DriverColour = "El controlador gestiona el color";

        static void Fill(ComboBox combo, PrintOption[] options, PrintOption? want)
        {
            combo.Items.Clear();
            foreach (PrintOption option in options)
                combo.Items.Add(option);
            combo.SelectedItem = want;
            if (combo.SelectedIndex < 0 && options.Length > 0)
                combo.SelectedIndex = 0;
            combo.IsEnabled = options.Length > 0;
        }

        TextBlock status = PrintWindows.Label("", "Argos.Brush.Warning");
        status.TextWrapping = TextWrapping.Wrap;
        status.MaxWidth = 740;
        status.Margin = new Thickness(0, 14, 0, 0);

        void Describe()
        {
            colourHint.Text = colour.SelectedIndex > 0
                ? "Argos convierte el papel a este perfil y le dice al controlador que no toque los " +
                  "números, igual que «Photoshop gestiona los colores». Hazlo coincidir con el papel."
                : "Decide el controlador. Elige un perfil arriba para convertir aquí.";
        }

        void Reload()
        {
            if (printers.SelectedItem is not string queue)
                return;

            caps = Printing.Read(queue);
            if (caps is null)
            {
                status.Text = $"No se pudo leer lo que admite {queue}. Comprueba que está encendida.";
                foreach (ComboBox combo in new[] { media, types, quality, bins, colour })
                    combo.IsEnabled = false;
                return;
            }

            status.Text = "";
            Fill(media, caps.MediaSizes, Printing.BestMedia(caps, size));
            Fill(types, caps.MediaTypes, Printing.Pick(caps.MediaTypes,
                "PhotographicHighGloss", "Premium Photo Paper Glossy", "Photographic"));
            Fill(quality, caps.Qualities, Printing.Pick(caps.Qualities, "HighQuality", "High", "Normal"));
            Fill(bins, caps.InputBins, Printing.Pick(caps.InputBins, "AutoSelect", "Auto"));

            borderless.IsEnabled = caps.Borderless;
            if (!caps.Borderless)
                borderless.IsChecked = false;

            profiles = caps.Profiles;
            colour.Items.Clear();
            colour.Items.Add(DriverColour);
            foreach (string profile in profiles)
                colour.Items.Add(Path.GetFileNameWithoutExtension(profile));
            int glossy = Array.FindIndex(profiles, path =>
                Path.GetFileNameWithoutExtension(path).EndsWith("Premium Glossy", StringComparison.OrdinalIgnoreCase));
            colour.SelectedIndex = glossy >= 0 ? glossy + 1 : 0;
            colour.IsEnabled = true;
            Describe();
        }

        foreach (PrinterInfo printer in Printing.Queues())
            printers.Items.Add(printer.Name);
        if (printers.Items.Count > 0)
            printers.SelectedIndex = 0;
        printers.SelectionChanged += (_, _) => Reload();
        colour.SelectionChanged += (_, _) => Describe();

        var body = new StackPanel { Margin = new Thickness(18, 18, 18, 4) };
        var columns = new StackPanel { Orientation = Orientation.Horizontal };
        columns.Children.Add(left);
        columns.Children.Add(grid);
        body.Children.Add(columns);
        body.Children.Add(status);

        string outcome = "";
        bool back = false;
        DockPanel root = PrintWindows.WithButtons(body, out Button print, out Button close);
        print.Content = "Imprimir (Intro)";
        print.MinWidth = 130;
        close.Content = "Volver (B)";
        close.IsCancel = false;
        close.Margin = new Thickness(8, 0, 0, 0);

        print.Click += (_, _) =>
        {
            if (caps is null)
                return;
            if (!int.TryParse(copies.Text, out int count) || count < 1 || count > caps.MaxCopies)
            {
                status.Text = $"Las copias tienen que estar entre 1 y {caps.MaxCopies}.";
                status.Foreground = PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod);
                copies.SelectAll();
                copies.Focus();
                return;
            }

            int colourIndex = colour.SelectedIndex;
            var job = new PrintJob(
                caps.Queue,
                (media.SelectedItem as PrintOption)?.Key,
                (types.SelectedItem as PrintOption)?.Key,
                (quality.SelectedItem as PrintOption)?.Key,
                (bins.SelectedItem as PrintOption)?.Key,
                Borderless: borderless.IsChecked == true,
                Landscape: landscape.IsChecked == true,
                Copies: count,
                ProfilePath: colourIndex > 0 && colourIndex - 1 < profiles.Length ? profiles[colourIndex - 1] : null);

            print.IsEnabled = false;
            PrintSendResult sent = Printing.Send(prepared, job);
            print.IsEnabled = true;

            if (sent.Ok)
            {
                var entry = new PrintLogEntry(
                    DateTime.Now,
                    photo.PhotoId,
                    photo.RelativePath,
                    size.Name,
                    size.WidthCm,
                    size.HeightCm,
                    (media.SelectedItem as PrintOption)?.Display,
                    (types.SelectedItem as PrintOption)?.Display,
                    (quality.SelectedItem as PrintOption)?.Display,
                    prepared.Dpi,
                    sheet.PixelWidth,
                    sheet.PixelHeight,
                    prepared.Enlargement,
                    count,
                    job.Borderless,
                    caps.Queue,
                    job.ProfilePath is null ? null : Path.GetFileNameWithoutExtension(job.ProfilePath));

                outcome = sent.Message + AppendToLog(photo, entry);
                window.DialogResult = true;
                return;
            }

            status.Text = sent.Message;
            status.Foreground = PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod);
        };
        close.Click += (_, _) =>
        {
            back = true;
            window.DialogResult = false;
        };

        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.B || e.IsRepeat || e.OriginalSource is TextBox)
                return;
            e.Handled = true;
            back = true;
            window.DialogResult = false;
        };

        Reload();
        window.Content = root;
        window.ShowDialog();
        return new PrintOutcome(outcome, back);
    }

    private static string AppendToLog(PrintPhotoInfo photo, PrintLogEntry entry)
    {
        try
        {
            bool written = PrintLogRepository.Append(photo.Session, entry);
            return written
                ? ""
                : " — impresión anotada en este equipo; se pasará al registro de la colección cuando se pueda escribir en ella.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo anotar la impresión: {ex.Message}");
            return $" — no se pudo anotar en el registro: {ex.Message}";
        }
    }
}
