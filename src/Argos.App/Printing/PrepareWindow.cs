using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Printing;

namespace Argos.App.Printing;

/// <summary>
/// Asistente de Preparar e imprimir: el papel, el encuadre y la resolución en una sola pantalla,
/// porque no son decisiones independientes. El papel fija la forma del marco y el marco fija la
/// resolución que queda.
/// </summary>
internal static class PrepareWindow
{
    /// <summary>
    /// Muestra el asistente. <paramref name="imageW"/> e <paramref name="imageH"/> son píxeles
    /// orientados a resolución completa; el recorte devuelto está en ese mismo espacio.
    /// </summary>
    public static PrepareChoice? Show(Window? owner, BitmapSource preview, int imageW, int imageH,
        PrepareChoice? initial = null)
    {
        if (imageW <= 0 || imageH <= 0)
            return null;

        Window window = PrintWindows.MakeWindow("Preparar e imprimir", owner);
        var stack = new StackPanel { Margin = new Thickness(18, 18, 18, 4) };

        bool photoLandscape = imageW >= imageH;
        PrintSize[] sizes = PrintPrep.Sizes;

        var combo = new ComboBox
        {
            MinWidth = 250,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        foreach (PrintSize size in sizes)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = $"{size.Name}   {(size.Landscape ? "apaisado" : "vertical")}",
                Background = size.Landscape == photoLandscape
                    ? PrintTheme.Brush("Argos.Brush.SelectionFill", Brushes.LightYellow)
                    : Brushes.Transparent,
            });
        }

        int seeded = initial is not null ? Array.IndexOf(sizes, initial.Size) : -1;
        combo.SelectedIndex = seeded >= 0 ? seeded : PrintPrep.DefaultIndex(photoLandscape);

        double viewScale = Math.Min(FramePad.FrameBox / imageW, FramePad.FrameBox / imageH);
        var pad = new FramePad(preview, imageW, imageH, editor: false);
        pad.Canvas.Width = Math.Max(1, Math.Round(imageW * viewScale));
        pad.Canvas.Height = Math.Max(1, Math.Round(imageH * viewScale));
        pad.Canvas.Cursor = Cursors.Hand;
        pad.Fit(pad.Canvas.Width, pad.Canvas.Height);

        Brush fieldBorder = PrintTheme.Brush("Argos.Brush.StrokeControl", Brushes.Gray);
        var padBox = new Border
        {
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            Child = pad.Canvas,
        };
        padBox.MouseEnter += (_, _) => padBox.BorderBrush = PrintTheme.Brush("Argos.Brush.Accent", Brushes.SteelBlue);
        padBox.MouseLeave += (_, _) => padBox.BorderBrush = fieldBorder;

        TextBox dpiBox = PrintWindows.Field(PrintPrep.DefaultDpi.ToString(CultureInfo.CurrentCulture));
        dpiBox.MinWidth = 72;

        TextBlock shapeLine = PrintWindows.Label("", "Argos.Brush.TextSecondary");
        TextBlock frameLine = PrintWindows.Label("", "Argos.Brush.TextPrimary");
        TextBlock outLine = PrintWindows.Label("", "Argos.Brush.TextPrimary");
        TextBlock qualityLine = PrintWindows.Label("", "Argos.Brush.TextSecondary");
        foreach (TextBlock text in new[] { shapeLine, qualityLine })
        {
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxWidth = 430;
        }

        double cx = 0, cy = 0, cw = imageW, ch = imageH;
        double angle = 0;
        double aspect = 1;

        PrintSize Chosen() => sizes[Math.Max(0, combo.SelectedIndex)];

        void ResetFrame()
        {
            (cw, ch) = PrintPrep.MaxCrop(imageW, imageH, aspect);
            cx = (imageW - cw) / 2;
            cy = (imageH - ch) / 2;
            angle = 0;
        }

        void AdoptSize()
        {
            aspect = Chosen().Aspect;
            ResetFrame();
        }

        void Draw() => pad.Draw(cx, cy, cw, ch, angle);

        if (initial is not null)
        {
            aspect = Chosen().Aspect;
            cx = initial.Crop.X;
            cy = initial.Crop.Y;
            cw = initial.Crop.Width;
            ch = initial.Crop.Height;
            angle = initial.Angle;
            dpiBox.Text = initial.Dpi.ToString(CultureInfo.CurrentCulture);
        }

        void DescribeOutput()
        {
            PrintSize size = Chosen();
            if (!int.TryParse(dpiBox.Text, out int dpi) || dpi < PrintPrep.MinDpi || dpi > PrintPrep.MaxDpi)
            {
                outLine.Text = $"→   {PrintPrep.MinDpi}–{PrintPrep.MaxDpi} dpi";
                outLine.Foreground = PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod);
                qualityLine.Text = "";
                return;
            }

            (int ow, int oh) = PrintPrep.PixelsFor(size, dpi);
            outLine.Text = $"→   {ow} × {oh} px";
            outLine.Foreground = PrintTheme.Brush("Argos.Brush.TextPrimary", Brushes.Black);

            int across = (int)Math.Round(cw);
            int native = (int)Math.Round(PrintPrep.NativeDpi(cw, size.WidthCm));
            double factor = ow / Math.Max(1.0, cw);

            qualityLine.Inlines.Clear();
            qualityLine.Inlines.Add(new Run("Marco: "));
            qualityLine.Inlines.Add(PrintWindows.Strong($"{across}"));
            qualityLine.Inlines.Add(new Run(" px · el papel necesita: "));
            qualityLine.Inlines.Add(PrintWindows.Strong($"{ow}"));

            if (factor > 1.005)
            {
                qualityLine.Inlines.Add(new Run(" px. Ampliado " +
                    factor.ToString("0.00", CultureInfo.InvariantCulture) + "×: solo "));
                qualityLine.Inlines.Add(PrintWindows.Strong($"{native}"));
                qualityLine.Inlines.Add(new Run($" dpi en {size.Name}."));
                qualityLine.Foreground = PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod);
            }
            else
            {
                qualityLine.Inlines.Add(new Run(" px. Sin pérdida hasta: "));
                qualityLine.Inlines.Add(PrintWindows.Strong($"{native}"));
                qualityLine.Inlines.Add(new Run($" dpi en {size.Name}."));
                qualityLine.Foreground = PrintTheme.Brush("Argos.Brush.TextSecondary", Brushes.DimGray);
            }
        }

        void Describe()
        {
            PrintSize size = Chosen();
            int keep = (int)Math.Round(100.0 * (cw * ch) / ((double)imageW * imageH));
            frameLine.Text = $"Marco {Math.Round(cw)} × {Math.Round(ch)} px   ·   " +
                             $"conserva el {keep} % de la foto";

            if (PrintPrep.AspectMatches(imageW, imageH, size.Aspect))
            {
                shapeLine.Text = $"La foto ya tiene la forma de {size.Name}: no hay que quitarle nada.";
                shapeLine.Foreground = PrintTheme.Brush("Argos.Brush.Success", Brushes.ForestGreen);
            }
            else
            {
                shapeLine.Text = $"{size.Name} es {Ratio(size.Aspect)} y la foto es " +
                                 $"{Ratio((double)imageW / imageH)}; algo tiene que salir.";
                shapeLine.Foreground = PrintTheme.Brush("Argos.Brush.TextSecondary", Brushes.DimGray);
            }

            DescribeOutput();
        }

        void OpenFraming()
        {
            FramedCrop? picked = FramingWindow.Show(window, preview, imageW, imageH,
                Chosen(), new Rect(cx, cy, cw, ch), angle);
            if (picked is null)
                return;

            cx = picked.Frame.X;
            cy = picked.Frame.Y;
            cw = picked.Frame.Width;
            ch = picked.Frame.Height;
            angle = picked.Angle;
            Draw();
            Describe();
        }

        padBox.PreviewMouseLeftButtonDown += (_, e) =>
        {
            OpenFraming();
            e.Handled = true;
        };

        combo.SelectionChanged += (_, _) =>
        {
            AdoptSize();
            Draw();
            Describe();
        };
        dpiBox.TextChanged += (_, _) => DescribeOutput();

        stack.Children.Add(PrintWindows.StepHeader(1, "Tamaño del papel", 0));
        stack.Children.Add(combo);

        TextBlock sizeHint = PrintWindows.Label(
            photoLandscape
                ? "La foto es apaisada; los papeles apaisados están teñidos en la lista."
                : "La foto es vertical; los papeles verticales están teñidos en la lista.",
            "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        sizeHint.Margin = new Thickness(0, 7, 0, 0);
        sizeHint.TextWrapping = TextWrapping.Wrap;
        sizeHint.MaxWidth = 430;
        stack.Children.Add(sizeHint);

        stack.Children.Add(PrintWindows.StepHeader(2, "Encuadre", 20));
        stack.Children.Add(shapeLine);
        stack.Children.Add(padBox);

        var reset = new Button { Content = "Restablecer", MinWidth = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
        PrintTheme.Styled(reset, "Argos.Button.Secondary");
        reset.Click += (_, _) =>
        {
            ResetFrame();
            Draw();
            Describe();
        };

        var reframe = new Button { Content = "Encuadrar…", MinWidth = 110, Height = 32 };
        PrintTheme.Styled(reframe, "Argos.Button.Secondary");
        reframe.Click += (_, _) => OpenFraming();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(reframe);
        buttons.Children.Add(reset);

        var frameRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        frameRow.Children.Add(buttons);
        frameRow.Children.Add(frameLine);
        stack.Children.Add(frameRow);

        TextBlock dragHint = PrintWindows.Label(
            "Haz clic en la foto para encuadrarla en una ventana del tamaño de la pantalla.",
            "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        dragHint.Margin = new Thickness(0, 2, 0, 0);
        dragHint.TextWrapping = TextWrapping.Wrap;
        dragHint.MaxWidth = 430;
        stack.Children.Add(dragHint);

        stack.Children.Add(PrintWindows.StepHeader(3, "Resolución", 20));
        var dpiRow = new StackPanel { Orientation = Orientation.Horizontal };
        dpiRow.Children.Add(dpiBox);
        dpiRow.Children.Add(PrintWindows.Label(" dpi", "Argos.Brush.TextSecondary", "Argos.Text.Caption"));
        outLine.Margin = new Thickness(18, 4, 0, 4);
        dpiRow.Children.Add(outLine);
        stack.Children.Add(dpiRow);
        stack.Children.Add(qualityLine);

        PrepareChoice? result = null;
        DockPanel root = PrintWindows.WithButtons(stack, out Button ok, out Button cancel);
        ok.Content = "Continuar a imprimir";
        ok.MinWidth = 160;
        ok.Click += (_, _) =>
        {
            if (!int.TryParse(dpiBox.Text, out int dpi) || dpi < PrintPrep.MinDpi || dpi > PrintPrep.MaxDpi)
            {
                dpiBox.SelectAll();
                dpiBox.Focus();
                return;
            }

            int rx = Math.Clamp((int)Math.Round(cx), 0, imageW - 1);
            int ry = Math.Clamp((int)Math.Round(cy), 0, imageH - 1);
            int rw = Math.Clamp((int)Math.Round(cw), 1, imageW - rx);
            int rh = Math.Clamp((int)Math.Round(ch), 1, imageH - ry);

            result = new PrepareChoice(Chosen(), new Int32Rect(rx, ry, rw, rh), dpi, angle);
            window.DialogResult = true;
        };
        cancel.Click += (_, _) => window.DialogResult = false;

        if (initial is null)
            AdoptSize();
        Draw();
        Describe();

        window.Content = root;
        combo.Loaded += (_, _) => combo.Focus();
        window.ShowDialog();
        return result;
    }

    private static string Ratio(double aspect)
        => aspect >= 1
            ? aspect.ToString("0.00", CultureInfo.InvariantCulture) + " : 1"
            : "1 : " + (1 / aspect).ToString("0.00", CultureInfo.InvariantCulture);
}
