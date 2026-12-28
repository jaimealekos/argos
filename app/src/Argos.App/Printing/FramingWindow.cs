using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Printing;

namespace Argos.App.Printing;

/// <summary>
/// La ventana de encuadre: la foto todo lo grande que permite la pantalla y nada más. Se abre al
/// 80 % del área de trabajo y se puede redimensionar porque encuadrar al píxel es lo único que una
/// miniatura no puede hacer.
/// </summary>
internal static class FramingWindow
{
    /// <summary>
    /// Abre el encuadre sobre la foto. Devuelve el marco en píxeles de imagen orientada y su giro,
    /// o null si el usuario cancela.
    /// </summary>
    public static FramedCrop? Show(Window? owner, BitmapSource photo, double imgW, double imgH,
        PrintSize size, Rect start, double startAngle, bool showDpi = true)
    {
        if (imgW <= 0 || imgH <= 0)
            return null;

        Window window = PrintWindows.MakeWindow($"Encuadre — {size.Name}", owner, resizable: true);
        Rect screen = PrintWindows.MonitorInDiu(owner);
        window.Width = Math.Max(560, 0.80 * screen.Width);
        window.Height = Math.Max(420, 0.80 * screen.Height);
        window.MinWidth = 480;
        window.MinHeight = 380;

        var pad = new FramePad(photo, imgW, imgH, editor: true);

        double aspect = size.Aspect;
        (double maxW, _) = PrintPrep.MaxCrop(imgW, imgH, aspect);
        double minW = Math.Min(maxW, maxW * 0.05);
        double cx = start.X, cy = start.Y, cw = start.Width, ch = start.Height;
        double angle = startAngle;

        double Rad() => angle * Math.PI / 180.0;

        void Bounds(out double ex, out double ey)
        {
            double c = Math.Abs(Math.Cos(Rad())), s = Math.Abs(Math.Sin(Rad()));
            ex = (cw * c + ch * s) / 2.0;
            ey = (cw * s + ch * c) / 2.0;
        }

        void ClampCenter(ref double midX, ref double midY)
        {
            Bounds(out double ex, out double ey);
            midX = ex <= imgW / 2 ? Math.Clamp(midX, ex, imgW - ex) : imgW / 2;
            midY = ey <= imgH / 2 ? Math.Clamp(midY, ey, imgH - ey) : imgH / 2;
        }

        void Constrain(ref double w, ref double midX, ref double midY)
        {
            double h = w / aspect;
            if (angle == 0)
            {
                midX = Math.Clamp(midX, w / 2, Math.Max(w / 2, imgW - w / 2));
                midY = Math.Clamp(midY, h / 2, Math.Max(h / 2, imgH - h / 2));
                return;
            }

            double c = Math.Abs(Math.Cos(Rad())), s = Math.Abs(Math.Sin(Rad()));
            double ex = (w * c + h * s) / 2.0, ey = (w * s + h * c) / 2.0;
            double roomX = Math.Min(midX, imgW - midX), roomY = Math.Min(midY, imgH - midY);
            double k = 1;
            if (ex > 0) k = Math.Min(k, roomX / ex);
            if (ey > 0) k = Math.Min(k, roomY / ey);
            if (k < 1) w = Math.Max(minW, w * k);

            h = w / aspect;
            ex = (w * c + h * s) / 2.0;
            ey = (w * s + h * c) / 2.0;
            midX = ex <= imgW / 2 ? Math.Clamp(midX, ex, imgW - ex) : imgW / 2;
            midY = ey <= imgH / 2 ? Math.Clamp(midY, ey, imgH - ey) : imgH / 2;
        }

        Point HandleImage(int i)
        {
            double u = i switch { 1 or 3 or 5 => cx + cw, 4 or 6 => cx + cw / 2, _ => cx };
            double v = i switch { 2 or 3 or 6 => cy + ch, 0 or 1 or 4 => cy, _ => cy + ch / 2 };
            if (angle != 0)
            {
                double midX = cx + cw / 2, midY = cy + ch / 2;
                double c = Math.Cos(Rad()), s = Math.Sin(Rad());
                double dx = u - midX, dy = v - midY;
                u = midX + dx * c - dy * s;
                v = midY + dx * s + dy * c;
            }

            return new Point(u, v);
        }

        double MaxWidthFromAnchor(double ax, double ay, int sx, int sy, double rad)
        {
            double c = Math.Cos(rad), s = Math.Sin(rad);
            double ac = Math.Abs(c), as_ = Math.Abs(s);
            double e = (ac + as_ / aspect) / 2.0, f = (as_ + ac / aspect) / 2.0;
            double px = (sx * c - sy * s / aspect) / 2.0;
            double py = (sx * s + sy * c / aspect) / 2.0;

            double upper = maxW;
            if (e - px > 1e-9) upper = Math.Min(upper, ax / (e - px));
            if (px + e > 1e-9) upper = Math.Min(upper, (imgW - ax) / (px + e));
            if (f - py > 1e-9) upper = Math.Min(upper, ay / (f - py));
            if (py + f > 1e-9) upper = Math.Min(upper, (imgH - ay) / (py + f));
            return upper;
        }

        TextBlock stats = PrintWindows.Label("", "Argos.Brush.TextPrimary");
        TextBlock hint = PrintWindows.Label(
            "Arrastra para mover  ·  esquinas y lados para redimensionar  ·  flechas curvas junto a las esquinas para girar " +
            "(Mayús, de 15 en 15°)  ·  " +
            "rueda para apretar  ·  flechas para ajustar, Mayús de diez en diez  ·  doble clic para encajar  ·  " +
            "botón derecho para una lupa de 2×", "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        stats.TextWrapping = TextWrapping.Wrap;
        hint.TextWrapping = TextWrapping.Wrap;

        var veilSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = FramePad.VeilDefaultPercent,
            Width = 220,
            SmallChange = 1,
            LargeChange = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        TextBox veilBox = PrintWindows.Field(FramePad.VeilDefaultPercent.ToString(CultureInfo.CurrentCulture));
        veilBox.MinWidth = 48;
        veilBox.Margin = new Thickness(8, 4, 0, 4);
        veilBox.TextChanged += (_, _) =>
        {
            if (!int.TryParse(veilBox.Text, out int percent) || percent is < 0 or > 100)
                return;
            if (veilSlider.Value != percent)
                veilSlider.Value = percent;
        };
        veilSlider.ValueChanged += (_, _) =>
        {
            int percent = (int)Math.Round(veilSlider.Value);
            string text = percent.ToString(CultureInfo.CurrentCulture);
            if (veilBox.Text != text)
                veilBox.Text = text;
            pad.SetVeilOpacity(percent / 100.0);
        };

        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        dimRow.Children.Add(PrintWindows.Label("Exterior", "Argos.Brush.TextSecondary", "Argos.Text.Caption"));
        dimRow.Children.Add(veilSlider);
        dimRow.Children.Add(veilBox);
        dimRow.Children.Add(PrintWindows.Label(" %", "Argos.Brush.TextSecondary", "Argos.Text.Caption"));

        void Describe()
        {
            int keep = (int)Math.Round(100.0 * (cw * ch) / (imgW * imgH));
            stats.Text = $"Marco {Math.Round(cw)} × {Math.Round(ch)} px  ·  {keep} % de la foto";
            if (showDpi)
            {
                double native = PrintPrep.NativeDpi(cw, size.WidthCm);
                stats.Text += $"  ·  {Math.Round(native)} dpi en {size.Name}";
            }

            if (angle != 0)
                stats.Text += $"  ·  {angle.ToString("0.#", CultureInfo.InvariantCulture)}°";
        }

        void Redraw()
        {
            pad.Draw(cx, cy, cw, ch, angle);
            Describe();
        }

        void Reset()
        {
            (cw, ch) = PrintPrep.MaxCrop(imgW, imgH, aspect);
            cx = (imgW - cw) / 2;
            cy = (imgH - ch) / 2;
            angle = 0;
        }

        void Place(double newWidth)
        {
            double midX = cx + cw / 2, midY = cy + ch / 2;
            double w = Math.Clamp(newWidth, minW, maxW);
            Constrain(ref w, ref midX, ref midY);
            cw = w;
            ch = w / aspect;
            cx = midX - cw / 2;
            cy = midY - ch / 2;
        }

        int mode = 0;
        int grabHandle = -1;
        double grabIx = 0, grabIy = 0;
        double grabMidX = 0, grabMidY = 0;
        double grabAngle = 0, grabPointerAngle = 0, rotStartW = 0;
        double grabRad = 0;
        int anchorSx = 1, anchorSy = 1;
        Point anchor = new();

        void ResizeFrom(int handle, double px, double py)
        {
            if (angle != 0)
            {
                ResizeRotated(handle, px, py);
                return;
            }

            if (handle >= FramePad.FirstEdgeHandle)
                ResizeEdge(handle, px, py);
            else
                ResizeCorner(handle, px, py);
        }

        void ResizeRotated(int handle, double px, double py)
        {
            double crad = Math.Cos(grabRad), srad = Math.Sin(grabRad);
            double dx = px - anchor.X, dy = py - anchor.Y;
            double d1 = dx * crad + dy * srad;
            double d2 = -dx * srad + dy * crad;

            if (handle < FramePad.FirstEdgeHandle)
            {
                double want = Math.Max(Math.Abs(d1), Math.Abs(d2) * aspect);
                double cap = Math.Max(minW, MaxWidthFromAnchor(anchor.X, anchor.Y, anchorSx, anchorSy, grabRad));
                double w = Math.Clamp(want, minW, cap);
                cw = w;
                ch = w / aspect;
                double midX = anchor.X + (anchorSx * w / 2) * crad - (anchorSy * ch / 2) * srad;
                double midY = anchor.Y + (anchorSx * w / 2) * srad + (anchorSy * ch / 2) * crad;
                ClampCenter(ref midX, ref midY);
                cx = midX - cw / 2;
                cy = midY - ch / 2;
                return;
            }

            double edgeW = handle switch
            {
                5 => d1,
                7 => -d1,
                4 => -d2 * aspect,
                _ => d2 * aspect,
            };
            double ew = Math.Clamp(edgeW, minW, maxW);
            double eh = ew / aspect;
            double emx, emy;
            if (handle == 5)
            {
                emx = anchor.X + (ew / 2) * crad;
                emy = anchor.Y + (ew / 2) * srad;
            }
            else if (handle == 7)
            {
                emx = anchor.X - (ew / 2) * crad;
                emy = anchor.Y - (ew / 2) * srad;
            }
            else if (handle == 4)
            {
                emx = anchor.X + (eh / 2) * srad;
                emy = anchor.Y - (eh / 2) * crad;
            }
            else
            {
                emx = anchor.X - (eh / 2) * srad;
                emy = anchor.Y + (eh / 2) * crad;
            }

            Constrain(ref ew, ref emx, ref emy);
            cw = ew;
            ch = cw / aspect;
            cx = emx - cw / 2;
            cy = emy - ch / 2;
        }

        void ResizeCorner(int handle, double px, double py)
        {
            bool right = handle is 1 or 3, bottom = handle is 2 or 3;
            double ax = right ? cx : cx + cw;
            double ay = bottom ? cy : cy + ch;

            double want = Math.Max(Math.Abs(px - ax), Math.Abs(py - ay) * aspect);
            double availW = right ? imgW - ax : ax;
            double availH = bottom ? imgH - ay : ay;

            cw = Math.Clamp(want, minW, Math.Max(minW, Math.Min(availW, availH * aspect)));
            ch = cw / aspect;
            cx = right ? ax : ax - cw;
            cy = bottom ? ay : ay - ch;
        }

        void ResizeEdge(int handle, double px, double py)
        {
            double midX = cx + cw / 2, midY = cy + ch / 2;
            double minH = minW / aspect;

            if (handle == 5)
            {
                double ax = cx;
                cw = Math.Clamp(px - ax, minW, Math.Max(minW, Math.Min(imgW - ax, imgH * aspect)));
                ch = cw / aspect;
                cx = ax;
                cy = Math.Clamp(midY - ch / 2, 0, Math.Max(0, imgH - ch));
            }
            else if (handle == 7)
            {
                double ax = cx + cw;
                cw = Math.Clamp(ax - px, minW, Math.Max(minW, Math.Min(ax, imgH * aspect)));
                ch = cw / aspect;
                cx = ax - cw;
                cy = Math.Clamp(midY - ch / 2, 0, Math.Max(0, imgH - ch));
            }
            else if (handle == 4)
            {
                double ay = cy + ch;
                ch = Math.Clamp(ay - py, minH, Math.Max(minH, Math.Min(ay, imgW / aspect)));
                cw = ch * aspect;
                cy = ay - ch;
                cx = Math.Clamp(midX - cw / 2, 0, Math.Max(0, imgW - cw));
            }
            else
            {
                double ay = cy;
                ch = Math.Clamp(py - ay, minH, Math.Max(minH, Math.Min(imgH - ay, imgW / aspect)));
                cw = ch * aspect;
                cy = ay;
                cx = Math.Clamp(midX - cw / 2, 0, Math.Max(0, imgW - cw));
            }
        }

        bool loupe = false;

        void CloseLoupe()
        {
            loupe = false;
            pad.HideLoupe();
            pad.Canvas.ReleaseMouseCapture();
            pad.Canvas.Cursor = Cursors.Arrow;
        }

        int HitHandle(Point p)
        {
            for (int i = 0; i < FramePad.HandleCount; i++)
            {
                Point center = pad.Handle(i, cx, cy, cw, ch, angle);
                if (Math.Abs(p.X - center.X) <= FramePad.HandleGrab &&
                    Math.Abs(p.Y - center.Y) <= FramePad.HandleGrab)
                    return i;
            }

            return -1;
        }

        Point ToLocal(Point p)
        {
            Point image = pad.ToImage(p);
            if (angle == 0)
                return image;

            double midX = cx + cw / 2, midY = cy + ch / 2;
            double c = Math.Cos(Rad()), s = Math.Sin(Rad());
            double dx = image.X - midX, dy = image.Y - midY;
            return new Point(midX + dx * c + dy * s, midY - dx * s + dy * c);
        }

        bool Inside(Point p)
        {
            Point image = ToLocal(p);
            return image.X >= cx && image.X <= cx + cw && image.Y >= cy && image.Y <= cy + ch;
        }

        bool InRotateZone(Point p)
        {
            for (int i = 0; i < 4; i++)
            {
                Point rotor = pad.Rotor(i, cx, cy, cw, ch, angle);
                double rx = p.X - rotor.X, ry = p.Y - rotor.Y;
                if (rx * rx + ry * ry <= FramePad.HandleGrab * FramePad.HandleGrab)
                    return true;
            }

            if (Inside(p))
                return false;
            for (int i = 0; i < 4; i++)
            {
                Point center = pad.Handle(i, cx, cy, cw, ch, angle);
                double dx = p.X - center.X, dy = p.Y - center.Y;
                if (dx * dx + dy * dy <= FramePad.RotateGrab * FramePad.RotateGrab)
                    return true;
            }

            return false;
        }

        bool trimmed = false;
        pad.Canvas.SizeChanged += (_, e) =>
        {
            pad.Fit(e.NewSize.Width, e.NewSize.Height);
            Redraw();

            if (trimmed || e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
                return;
            trimmed = true;
            window.Width -= Math.Max(0, e.NewSize.Width - imgW * pad.Scale - 2 * pad.Margin);
            window.Height -= Math.Max(0, e.NewSize.Height - imgH * pad.Scale - 2 * pad.Margin);
        };

        pad.Canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (loupe)
                return;

            Point p = e.GetPosition(pad.Canvas);
            if (e.ClickCount == 2)
            {
                Reset();
                Redraw();
                e.Handled = true;
                return;
            }

            grabHandle = HitHandle(p);
            if (grabHandle >= 0)
                mode = 2;
            else if (InRotateZone(p))
                mode = 3;
            else if (Inside(p))
                mode = 1;
            else
                return;

            Point image = pad.ToImage(p);
            grabIx = image.X;
            grabIy = image.Y;
            grabMidX = cx + cw / 2;
            grabMidY = cy + ch / 2;
            grabRad = Rad();

            if (mode == 2)
            {
                anchor = HandleImage(grabHandle < FramePad.FirstEdgeHandle
                    ? grabHandle switch { 0 => 3, 1 => 2, 2 => 1, _ => 0 }
                    : grabHandle switch { 4 => 6, 5 => 7, 6 => 4, _ => 5 });
                anchorSx = grabHandle is 1 or 3 ? 1 : -1;
                anchorSy = grabHandle is 2 or 3 ? 1 : -1;
            }
            else if (mode == 3)
            {
                grabAngle = angle;
                rotStartW = cw;
                grabPointerAngle = Math.Atan2(image.Y - grabMidY, image.X - grabMidX);
            }

            pad.Canvas.CaptureMouse();
            e.Handled = true;
        };

        pad.Canvas.MouseMove += (_, e) =>
        {
            Point p = e.GetPosition(pad.Canvas);
            if (loupe)
            {
                pad.MoveLoupe(p);
                return;
            }

            if (mode == 0)
            {
                int handle = HitHandle(p);
                pad.Canvas.Cursor = handle switch
                {
                    0 or 3 => Cursors.SizeNWSE,
                    1 or 2 => Cursors.SizeNESW,
                    4 or 6 => Cursors.SizeNS,
                    5 or 7 => Cursors.SizeWE,
                    _ => InRotateZone(p) ? Cursors.Hand : Inside(p) ? Cursors.SizeAll : Cursors.Arrow,
                };
                return;
            }

            Point image = pad.ToImage(p);
            if (mode == 2)
            {
                ResizeFrom(grabHandle, image.X, image.Y);
            }
            else if (mode == 3)
            {
                double bearing = Math.Atan2(image.Y - grabMidY, image.X - grabMidX);
                double delta = Math.IEEERemainder(bearing - grabPointerAngle, 2 * Math.PI);
                double turned = Math.IEEERemainder(grabAngle + delta * 180.0 / Math.PI, 360.0);
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                    turned = Math.Round(turned / 15.0) * 15.0;
                else if (Math.Abs(turned) < 0.5)
                    turned = 0;
                angle = turned <= -180.0 ? turned + 360.0 : turned;
                double midX = grabMidX, midY = grabMidY;
                double w = rotStartW;
                Constrain(ref w, ref midX, ref midY);
                cw = w;
                ch = w / aspect;
                cx = midX - cw / 2;
                cy = midY - ch / 2;
            }
            else
            {
                double midX = grabMidX + (image.X - grabIx), midY = grabMidY + (image.Y - grabIy);
                ClampCenter(ref midX, ref midY);
                cx = midX - cw / 2;
                cy = midY - ch / 2;
            }

            Redraw();
        };

        pad.Canvas.MouseLeftButtonUp += (_, _) =>
        {
            if (mode == 0)
                return;
            mode = 0;
            grabHandle = -1;
            pad.Canvas.ReleaseMouseCapture();
        };

        pad.Canvas.MouseRightButtonDown += (_, e) =>
        {
            if (mode != 0)
                return;
            loupe = true;
            pad.ShowLoupe(e.GetPosition(pad.Canvas));
            pad.Canvas.CaptureMouse();
            pad.Canvas.Cursor = Cursors.Cross;
            e.Handled = true;
        };

        pad.Canvas.MouseRightButtonUp += (_, _) =>
        {
            if (loupe)
                CloseLoupe();
        };

        pad.Canvas.LostMouseCapture += (_, _) =>
        {
            if (loupe)
                CloseLoupe();
        };

        pad.Canvas.MouseWheel += (_, e) =>
        {
            Place(cw * (e.Delta > 0 ? 0.94 : 1 / 0.94));
            Redraw();
            e.Handled = true;
        };

        void ShowFullScreen()
        {
            SheetFullScreenWindow.ShowFramed(window, photo, imgW, imgH, cx, cy, cw, ch, angle);
        }

        FramedCrop? result = null;
        var full = new Button { Content = "Vista a pantalla completa (F)", MinWidth = 190, Height = 32, Focusable = false };
        full.Click += (_, _) => ShowFullScreen();

        DockPanel root = PrintWindows.WithButtons(
            BodyOf(pad, stats, hint, dimRow), out Button ok, out Button cancel, full);
        ok.Content = "Listo (Intro)";
        ok.MinWidth = 120;
        cancel.Content = "Cancelar (Esc)";
        ok.Click += (_, _) =>
        {
            result = new FramedCrop(new Rect(cx, cy, cw, ch), angle);
            window.DialogResult = true;
        };
        cancel.Click += (_, _) => window.DialogResult = false;

        window.PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox)
                return;

            if (e.Key == Key.F)
            {
                e.Handled = true;
                if (!e.IsRepeat)
                    ShowFullScreen();
                return;
            }

            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            double dx = e.Key switch { Key.Left => -step, Key.Right => step, _ => 0 };
            double dy = e.Key switch { Key.Up => -step, Key.Down => step, _ => 0 };
            if (dx == 0 && dy == 0)
                return;

            double midX = cx + cw / 2 + dx, midY = cy + ch / 2 + dy;
            ClampCenter(ref midX, ref midY);
            cx = midX - cw / 2;
            cy = midY - ch / 2;
            Redraw();
            e.Handled = true;
        };

        window.Content = root;
        Redraw();
        window.ShowDialog();
        return result;
    }

    private static DockPanel BodyOf(FramePad pad, TextBlock stats, TextBlock hint, UIElement dimRow)
    {
        var texts = new StackPanel { Margin = new Thickness(18, 10, 18, 0) };
        texts.Children.Add(stats);
        texts.Children.Add(hint);
        texts.Children.Add(dimRow);

        var body = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(texts, Dock.Bottom);
        body.Children.Add(texts);
        body.Children.Add(new Border
        {
            BorderBrush = PrintTheme.Brush("Argos.Brush.StrokeControl", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(18, 18, 18, 0),
            Child = pad.Canvas,
        });
        return body;
    }
}
