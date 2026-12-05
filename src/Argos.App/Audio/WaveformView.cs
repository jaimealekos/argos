using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Argos.Core.Audio;

namespace Argos.App.Audio;

/// <summary>
/// Forma de onda dibujada barra a barra con <see cref="OnRender"/>: lo escuchado en ámbar y lo
/// pendiente en gris, con cursor, clic para buscar, arrastre, rueda y flechas. Sin un elemento por
/// barra (docs/modulos/notas-reproductor.md §2).
/// </summary>
public sealed class WaveformView : FrameworkElement
{
    private const double BarWidth = WaveformGeometry.BarWidth;
    private const double BarGap = WaveformGeometry.BarGap;
    private const double CursorWidth = 2;
    private const int WheelSeconds = 5;

    /// <summary>Onda a pintar.</summary>
    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(
        nameof(Peaks), typeof(WaveformPeaks), typeof(WaveformView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Posición de reproducción.</summary>
    public static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
        nameof(Position), typeof(TimeSpan), typeof(WaveformView),
        new FrameworkPropertyMetadata(TimeSpan.Zero, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Duración total.</summary>
    public static readonly DependencyProperty DurationProperty = DependencyProperty.Register(
        nameof(Duration), typeof(TimeSpan), typeof(WaveformView),
        new FrameworkPropertyMetadata(TimeSpan.Zero, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Se está calculando la onda: barra plana con opacidad animada.</summary>
    public static readonly DependencyProperty IsCalculatingProperty = DependencyProperty.Register(
        nameof(IsCalculating), typeof(bool), typeof(WaveformView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnCalculatingChanged));

    /// <summary>Permite buscar con el ratón y el teclado.</summary>
    public static readonly DependencyProperty IsInteractiveProperty = DependencyProperty.Register(
        nameof(IsInteractive), typeof(bool), typeof(WaveformView),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _dragging;
    private Point? _hover;

    /// <summary>Crea la onda accesible por teclado.</summary>
    public WaveformView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(this, "Forma de onda de la nota");
        System.Windows.Automation.AutomationProperties.SetHelpText(this,
            "Clic para saltar a un punto; flechas izquierda y derecha, cinco segundos.");
    }

    /// <summary>Pide cambiar la posición de reproducción.</summary>
    public event EventHandler<TimeSpan>? SeekRequested;

    /// <summary>Se lanza al soltar un clic o un arrastre sobre la onda: la nota debe sonar desde ahí.</summary>
    public event EventHandler? PlayRequested;

    /// <summary>Onda.</summary>
    public WaveformPeaks? Peaks
    {
        get => (WaveformPeaks?)GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    /// <summary>Posición actual.</summary>
    public TimeSpan Position
    {
        get => (TimeSpan)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    /// <summary>Duración.</summary>
    public TimeSpan Duration
    {
        get => (TimeSpan)GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    /// <summary>Calculando la onda.</summary>
    public bool IsCalculating
    {
        get => (bool)GetValue(IsCalculatingProperty);
        set => SetValue(IsCalculatingProperty, value);
    }

    /// <summary>Se puede interactuar.</summary>
    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        Brush played = (Brush)(TryFindResource("Argos.Brush.Audio.Played") ?? Brushes.Goldenrod);
        Brush pending = (Brush)(TryFindResource("Argos.Brush.Audio.Pending") ?? Brushes.Gray);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        if (IsCalculating || Peaks is null)
        {
            double line = Math.Max(2, height * 0.12);
            dc.DrawRectangle(pending, null, new Rect(0, (height - line) / 2, width, line));
            DrawHover(dc, width, height);
            return;
        }

        int bars = WaveformGeometry.BarCount(width);
        if (bars == 0)
            return;

        TimeSpan total = Duration > TimeSpan.Zero ? Duration : Peaks.Duration;
        double playedX = WaveformGeometry.XFromPosition(Position, total, width);
        double middle = height / 2;
        double maxHalf = Math.Max(1, middle - 1);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            for (int index = 0; index < bars; index++)
            {
                (float min, float max) = Peaks.Bucket(index, bars);
                double x = index * (BarWidth + BarGap);
                double top = middle - Math.Max(1, Math.Abs(max) * maxHalf);
                double bottom = middle + Math.Max(1, Math.Abs(min) * maxHalf);
                context.BeginFigure(new Point(x, top), isFilled: true, isClosed: true);
                context.LineTo(new Point(x + BarWidth, top), isStroked: false, isSmoothJoin: false);
                context.LineTo(new Point(x + BarWidth, bottom), isStroked: false, isSmoothJoin: false);
                context.LineTo(new Point(x, bottom), isStroked: false, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        var clip = new RectangleGeometry(new Rect(0, 0, playedX, height));
        clip.Freeze();
        dc.PushClip(clip);
        dc.DrawGeometry(played, null, geometry);
        dc.Pop();
        dc.DrawGeometry(pending, null, geometry);

        double cursor = Math.Clamp(playedX, 0, Math.Max(0, width - CursorWidth));
        dc.DrawRectangle(played, null, new Rect(cursor, 0, CursorWidth, height));
        DrawHover(dc, width, height);
    }

    private void DrawHover(DrawingContext dc, double width, double height)
    {
        if (_hover is not Point point)
            return;

        Brush line = (Brush)(TryFindResource("Argos.Brush.TextPrimary") ?? Brushes.White);
        double x = Math.Clamp(point.X, 0, width);
        dc.DrawRectangle(line, null, new Rect(x, 0, 1, height));

        TimeSpan total = Duration > TimeSpan.Zero ? Duration : Peaks?.Duration ?? TimeSpan.Zero;
        TimeSpan time = WaveformGeometry.PositionFromX(x, width, total);
        FontFamily family = TryFindResource("Argos.Font.Text") as FontFamily ?? new FontFamily("Segoe UI");
        var text = new FormattedText(
            time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                : time.ToString(@"m\:ss", CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            11, line, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double left = Math.Clamp(x + 4, 0, Math.Max(0, width - text.Width - 4));
        dc.DrawText(text, new Point(left, 2));
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hover = e.GetPosition(this);
        if (_dragging)
            SeekTo(e.GetPosition(this).X);
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsInteractive)
            return;

        Focus();
        _dragging = true;
        CaptureMouse();
        SeekTo(e.GetPosition(this).X);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging)
            return;

        _dragging = false;
        ReleaseMouseCapture();
        PlayRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsInteractive)
            return;

        SeekRequested?.Invoke(this, Position + TimeSpan.FromSeconds(e.Delta > 0 ? WheelSeconds : -WheelSeconds));
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsInteractive)
            return;

        if (e.Key == Key.Left)
        {
            SeekRequested?.Invoke(this, Position - TimeSpan.FromSeconds(WheelSeconds));
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            SeekRequested?.Invoke(this, Position + TimeSpan.FromSeconds(WheelSeconds));
            e.Handled = true;
        }
    }

    private void SeekTo(double x)
    {
        TimeSpan total = Duration > TimeSpan.Zero ? Duration : Peaks?.Duration ?? TimeSpan.Zero;
        SeekRequested?.Invoke(this, WaveformGeometry.PositionFromX(x, ActualWidth, total));
    }

    private static void OnCalculatingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (WaveformView)d;
        if ((bool)e.NewValue)
        {
            var animation = new DoubleAnimation(0.45, 1, TimeSpan.FromMilliseconds(800))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
            };
            view.BeginAnimation(OpacityProperty, animation);
        }
        else
        {
            view.BeginAnimation(OpacityProperty, null);
            view.Opacity = 1;
        }
    }
}
