using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Argos.App.Printing;

/// <summary>El papel (o el marco) a pantalla completa y nada más. Cualquier clic, Esc o F lo cierra.</summary>
internal static class SheetFullScreenWindow
{
    /// <summary>Muestra el papel ya preparado, tal como saldrá de la impresora.</summary>
    public static void ShowPrepared(Window? owner, BitmapSource sheet)
    {
        BitmapSource source = sheet;
        Show(owner, "argos", root =>
        {
            var image = new Image { Source = source, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            root.Children.Add(image);
        });
    }

    /// <summary>
    /// Muestra el recorte enderezado y ampliado hasta llenar la pantalla. No copia píxeles: escala
    /// la foto entera bajo un recorte del tamaño exacto del marco.
    /// </summary>
    public static void ShowFramed(Window? owner, BitmapSource photo, double imgW, double imgH,
        double cx, double cy, double cw, double ch, double angle)
    {
        Rect screen = PrintWindows.MonitorInDiu(owner);
        double screenW = screen.Width, screenH = screen.Height;
        double fit = Math.Min(screenW / cw, screenH / ch);
        double showW = cw * fit, showH = ch * fit;
        double midX = cx + cw / 2, midY = cy + ch / 2;

        BitmapSource source = photo;
        Show(owner, "argos", root =>
        {
            var image = new Image
            {
                Source = source,
                Width = imgW,
                Height = imgH,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            var turn = new TransformGroup();
            turn.Children.Add(new TranslateTransform(-midX, -midY));
            turn.Children.Add(new RotateTransform(-angle));
            turn.Children.Add(new ScaleTransform(fit, fit));
            turn.Children.Add(new TranslateTransform(showW / 2, showH / 2));
            image.RenderTransform = turn;

            var clip = new Grid
            {
                Width = showW,
                Height = showH,
                Background = Brushes.Black,
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            clip.Children.Add(image);
            root.Children.Add(clip);
        });
    }

    private static void Show(Window? owner, string title, Action<Grid> build)
    {
        Rect screen = PrintWindows.MonitorInDiu(owner);
        var window = new Window
        {
            Title = title,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = screen.Left,
            Top = screen.Top,
            Width = screen.Width,
            Height = screen.Height,
            Cursor = Cursors.Hand,
            Topmost = true,
        };
        if (owner is not null)
            window.Owner = owner;

        var root = new Grid { Background = Brushes.Black };
        build(root);
        window.Content = root;

        window.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            window.Close();
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter or Key.Space or Key.F)
            {
                e.Handled = true;
                window.Close();
            }
        };
        window.ShowDialog();
    }
}
