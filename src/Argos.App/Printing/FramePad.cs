using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Argos.App.Printing;

/// <summary>
/// El marco sobre la foto: la imagen encajada en el lienzo, el exterior velado y el marco encima.
/// El marco vive en píxeles de la imagen orientada, así que el mismo estado dibuja la vista previa
/// del asistente y la ventana grande.
/// </summary>
internal sealed class FramePad
{
    /// <summary>Lado mayor de la vista previa del asistente, en DIU.</summary>
    public const double FrameBox = 380;

    /// <summary>Lado de un tirador.</summary>
    public const double HandleSize = 13;

    /// <summary>Distancia a la que un clic agarra un tirador.</summary>
    public const double HandleGrab = 15;

    /// <summary>Radio de la zona de giro alrededor de una esquina.</summary>
    public const double RotateGrab = 40;

    /// <summary>
    /// Borde negro alrededor de la foto en el editor, para que la zona de giro de las esquinas se
    /// pueda agarrar aunque el marco llegue al borde de la foto (tarea 147).
    /// </summary>
    public const double EditorMargin = RotateGrab;

    /// <summary>Distancia del asa de giro a su esquina, hacia fuera en diagonal.</summary>
    public const double RotorOffset = 22;

    /// <summary>Tamaño del glifo del asa de giro.</summary>
    public const double RotorSize = 16;

    /// <summary>Lado de la lupa.</summary>
    public const double LoupeSize = 240;

    /// <summary>Aumentos de la lupa.</summary>
    public const double LoupeZoom = 2;

    /// <summary>Número de tiradores: cuatro esquinas y el centro de cada lado.</summary>
    public const int HandleCount = 8;

    /// <summary>Primer tirador de lado; por debajo son esquinas.</summary>
    public const int FirstEdgeHandle = 4;

    /// <summary>Opacidad inicial del velo, en porcentaje.</summary>
    public const int VeilDefaultPercent = 67;

    private readonly Canvas _scene;
    private readonly Rectangle? _loupe;
    private readonly VisualBrush? _loupeBrush;
    private readonly Image _photo;
    private readonly RectangleGeometry _outer = new();
    private readonly RectangleGeometry _hole = new();
    private readonly Rectangle _frame;
    private readonly Path _veil;
    private readonly Line[] _thirds;
    private readonly Rectangle[] _handles;
    private readonly TextBlock[] _rotors;
    private readonly double _imgW, _imgH;
    private readonly double _margin;

    /// <summary>Lienzo que se coloca en la ventana.</summary>
    public Canvas Canvas { get; } = new() { Background = Brushes.Black, ClipToBounds = true };

    /// <summary>DIU de pantalla por píxel de imagen.</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Origen de la foto dentro del lienzo.</summary>
    public double OffX { get; private set; }

    /// <summary>Origen de la foto dentro del lienzo.</summary>
    public double OffY { get; private set; }

    /// <summary>
    /// Construye el lienzo. <paramref name="editor"/> añade tercios, tiradores y lupa; la vista
    /// previa del asistente no los lleva porque no se pueden agarrar.
    /// </summary>
    public FramePad(BitmapSource photo, double imgW, double imgH, bool editor)
    {
        _imgW = imgW;
        _imgH = imgH;
        _margin = editor ? EditorMargin : 0;

        _scene = new Canvas();
        Canvas.Children.Add(_scene);

        _photo = new Image { Source = photo, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_photo, BitmapScalingMode.HighQuality);
        _scene.Children.Add(_photo);

        var veilGeometry = new GeometryGroup { FillRule = FillRule.EvenOdd };
        veilGeometry.Children.Add(_outer);
        veilGeometry.Children.Add(_hole);
        _veil = new Path
        {
            Fill = PrintTheme.Brush("Argos.Brush.Viewer.Veil.Dark",
                new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0))),
            Data = veilGeometry,
            IsHitTestVisible = false,
            Opacity = VeilDefaultPercent / 100.0,
        };
        _scene.Children.Add(_veil);

        _thirds = editor ? new Line[4] : [];
        for (int i = 0; i < _thirds.Length; i++)
        {
            _thirds[i] = new Line
            {
                Stroke = PrintTheme.Brush("Argos.Brush.Overlay.Ring", Brushes.White),
                StrokeThickness = 1,
                Opacity = 0.4,
                IsHitTestVisible = false,
            };
            _scene.Children.Add(_thirds[i]);
        }

        _frame = new Rectangle
        {
            Stroke = PrintTheme.Brush("Argos.Brush.Overlay.Ring", Brushes.White),
            StrokeThickness = 1,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        _scene.Children.Add(_frame);

        _handles = editor ? new Rectangle[HandleCount] : [];
        for (int i = 0; i < _handles.Length; i++)
        {
            _handles[i] = new Rectangle
            {
                Width = HandleSize,
                Height = HandleSize,
                Fill = PrintTheme.Brush("Argos.Brush.Overlay.Ring", Brushes.White),
                Stroke = PrintTheme.Brush("Argos.Brush.Viewer.Background", Brushes.Black),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            };
            _scene.Children.Add(_handles[i]);
        }

        _rotors = editor ? new TextBlock[4] : [];
        for (int i = 0; i < _rotors.Length; i++)
        {
            _rotors[i] = new TextBlock
            {
                Text = "",
                FontFamily = Application.Current?.TryFindResource("Argos.Font.Icons") as FontFamily
                    ?? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = RotorSize,
                Width = RotorSize,
                Height = RotorSize,
                TextAlignment = TextAlignment.Center,
                Foreground = PrintTheme.Brush("Argos.Brush.Overlay.Ring", Brushes.White),
                Opacity = 0.85,
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 3,
                    ShadowDepth = 0,
                    Opacity = 0.9,
                },
            };
            _scene.Children.Add(_rotors[i]);
        }

        if (editor)
        {
            _loupeBrush = new VisualBrush
            {
                Visual = _scene,
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill,
            };
            _loupe = new Rectangle
            {
                Width = LoupeSize,
                Height = LoupeSize,
                Fill = _loupeBrush,
                Stroke = PrintTheme.Brush("Argos.Brush.Overlay.Ring", Brushes.White),
                StrokeThickness = 1,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Canvas.Children.Add(_loupe);
        }
    }

    /// <summary>Encaja la foto en un lienzo de este tamaño y recuerda la transformación.</summary>
    public void Fit(double w, double h)
    {
        if (w <= 0 || h <= 0 || _imgW <= 0 || _imgH <= 0)
            return;

        _scene.Width = w;
        _scene.Height = h;
        double room = 2 * _margin;
        Scale = Math.Max(1e-6, Math.Min((w - room) / _imgW, (h - room) / _imgH));
        double dw = _imgW * Scale, dh = _imgH * Scale;
        OffX = Math.Round((w - dw) / 2);
        OffY = Math.Round((h - dh) / 2);

        _photo.Width = dw;
        _photo.Height = dh;
        Canvas.SetLeft(_photo, OffX);
        Canvas.SetTop(_photo, OffY);
        _outer.Rect = new Rect(OffX, OffY, dw, dh);
    }

    /// <summary>Borde alrededor de la foto que el lienzo reserva, en DIU.</summary>
    public double Margin => _margin;

    /// <summary>Cuánto se oscurece el exterior del marco: 0 limpio, 1 opaco.</summary>
    public void SetVeilOpacity(double fraction) => _veil.Opacity = Math.Clamp(fraction, 0, 1);

    /// <summary>Pone la lupa bajo el puntero. Solo el editor.</summary>
    public void ShowLoupe(Point at)
    {
        if (_loupe is null)
            return;
        MoveLoupe(at);
        _loupe.Visibility = Visibility.Visible;
    }

    /// <summary>Sigue al puntero.</summary>
    public void MoveLoupe(Point at)
    {
        if (_loupe is null || _loupeBrush is null)
            return;

        _loupeBrush.Viewbox = new Rect(at.X - LoupeSize / (2.0 * LoupeZoom),
                                       at.Y - LoupeSize / (2.0 * LoupeZoom),
                                       LoupeSize / LoupeZoom,
                                       LoupeSize / LoupeZoom);
        Canvas.SetLeft(_loupe, at.X - LoupeSize / 2);
        Canvas.SetTop(_loupe, at.Y - LoupeSize / 2);
    }

    /// <summary>Oculta la lupa.</summary>
    public void HideLoupe()
    {
        if (_loupe is not null)
            _loupe.Visibility = Visibility.Collapsed;
    }

    /// <summary>Dibuja el marco en píxeles de imagen.</summary>
    public void Draw(double cx, double cy, double cw, double ch, double angle)
    {
        double x = OffX + cx * Scale, y = OffY + cy * Scale;
        double w = cw * Scale, h = ch * Scale;
        double midX = x + w / 2, midY = y + h / 2;
        _hole.Rect = new Rect(x, y, w, h);
        _hole.Transform = angle == 0 ? null : new RotateTransform(angle, midX, midY);

        _frame.Width = w;
        _frame.Height = h;
        Canvas.SetLeft(_frame, x);
        Canvas.SetTop(_frame, y);
        _frame.RenderTransform = angle == 0 ? null : new RotateTransform(angle, w / 2, h / 2);

        for (int i = 0; i + 2 < _thirds.Length; i++)
        {
            Line vertical = _thirds[i];
            vertical.X1 = vertical.X2 = x + w * (i + 1) / 3.0;
            vertical.Y1 = y;
            vertical.Y2 = y + h;
            vertical.RenderTransform = angle == 0 ? null : new RotateTransform(angle, midX, midY);

            Line horizontal = _thirds[i + 2];
            horizontal.Y1 = horizontal.Y2 = y + h * (i + 1) / 3.0;
            horizontal.X1 = x;
            horizontal.X2 = x + w;
            horizontal.RenderTransform = angle == 0 ? null : new RotateTransform(angle, midX, midY);
        }

        for (int i = 0; i < _handles.Length; i++)
        {
            Point center = Handle(i, cx, cy, cw, ch, angle);
            Canvas.SetLeft(_handles[i], center.X - HandleSize / 2);
            Canvas.SetTop(_handles[i], center.Y - HandleSize / 2);
            _handles[i].RenderTransform = angle == 0
                ? null
                : new RotateTransform(angle, HandleSize / 2, HandleSize / 2);
        }

        for (int i = 0; i < _rotors.Length; i++)
        {
            Point center = Rotor(i, cx, cy, cw, ch, angle);
            Canvas.SetLeft(_rotors[i], center.X - RotorSize / 2);
            Canvas.SetTop(_rotors[i], center.Y - RotorSize / 2);
        }
    }

    /// <summary>
    /// Centro del asa de giro de la esquina <paramref name="i"/> (0..3), en unidades del lienzo:
    /// a <see cref="RotorOffset"/> de la esquina, hacia fuera en la diagonal del marco girado.
    /// </summary>
    public Point Rotor(int i, double cx, double cy, double cw, double ch, double angle)
    {
        Point corner = Handle(i, cx, cy, cw, ch, angle);
        Point mid = Handle(-1, cx, cy, cw, ch, angle);
        double dx = corner.X - mid.X, dy = corner.Y - mid.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9)
            return corner;
        return new Point(corner.X + dx / len * RotorOffset, corner.Y + dy / len * RotorOffset);
    }

    /// <summary>Punto del lienzo a píxeles de imagen.</summary>
    public Point ToImage(Point p) => new((p.X - OffX) / Scale, (p.Y - OffY) / Scale);

    /// <summary>
    /// Tirador 0=SI 1=SD 2=II 3=ID, luego 4=arriba 5=derecha 6=abajo 7=izquierda del marco, en
    /// unidades del lienzo, tras girarlo <paramref name="angle"/> sobre su centro; -1 es el centro.
    /// </summary>
    public Point Handle(int i, double cx, double cy, double cw, double ch, double angle)
    {
        double u = i switch { -1 or 4 or 6 => cx + cw / 2, 1 or 3 or 5 => cx + cw, _ => cx };
        double v = i switch { -1 or 5 or 7 => cy + ch / 2, 2 or 3 or 6 => cy + ch, _ => cy };

        if (angle != 0)
        {
            double midX = cx + cw / 2, midY = cy + ch / 2;
            double rad = angle * Math.PI / 180.0;
            double c = Math.Cos(rad), s = Math.Sin(rad);
            double dx = u - midX, dy = v - midY;
            u = midX + dx * c - dy * s;
            v = midY + dx * s + dy * c;
        }

        return new Point(OffX + u * Scale, OffY + v * Scale);
    }
}
