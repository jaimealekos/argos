using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Audio;
using Argos.Core.Audio;

namespace Argos.App.Memory;

/// <summary>
/// Dibujo del monitor de la entrevista (tarea 163, módulo 4): onda de toda la sesión, tramos de
/// foto, cortes, eje de tiempo y marca del directo. Sin un elemento por barra ni por marca: todo se
/// pinta en <see cref="OnRender"/> y las miniaturas las coloca el control que lo contiene.
/// </summary>
public sealed class InterviewMonitorView : FrameworkElement
{
    /// <summary>Alto total del área de dibujo (banda de miniaturas, onda y eje).</summary>
    public const double TotalHeight = 96;

    /// <summary>Altura desde la que una barra ya no crece más: el silencio total mide 0.</summary>
    public const double FloorDb = -54;

    private const double ThumbnailBandHeight = 28;
    private const double WaveHeight = 52;
    private const double AxisHeight = 16;
    private const double AxisTop = TotalHeight - AxisHeight;
    private const double AxisFontSize = 10;
    private const double MinSegmentMs = InterviewAudioProcessor.MinSegmentMs;
    private const double HatchSpacing = 6;
    private const double CentralLineOpacity = 0.3;
    private const int MaxCachedLabels = 200;

    private static readonly float FloorPeak = (float)Math.Pow(10, FloorDb / 20.0);
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly long[] TickStepsMs =
    {
        1_000, 2_000, 5_000, 10_000, 15_000, 30_000,
        60_000, 120_000, 300_000, 600_000, 900_000, 1_800_000,
        3_600_000, 7_200_000, 14_400_000,
    };

    /// <summary>Onda de la sesión que se dibuja.</summary>
    public static readonly DependencyProperty WaveformProperty = DependencyProperty.Register(
        nameof(Waveform), typeof(LiveWaveform), typeof(InterviewMonitorView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Cambios de foto de la sesión, en orden.</summary>
    public static readonly DependencyProperty PhotosProperty = DependencyProperty.Register(
        nameof(Photos), typeof(IReadOnlyList<InterviewPhotoEvent>), typeof(InterviewMonitorView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Instante del borde izquierdo visible.</summary>
    public static readonly DependencyProperty StartMsProperty = DependencyProperty.Register(
        nameof(StartMs), typeof(long), typeof(InterviewMonitorView),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Ancho de la ventana visible.</summary>
    public static readonly DependencyProperty SpanMsProperty = DependencyProperty.Register(
        nameof(SpanMs), typeof(long), typeof(InterviewMonitorView),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Duración de lo grabado.</summary>
    public static readonly DependencyProperty DurationMsProperty = DependencyProperty.Register(
        nameof(DurationMs), typeof(long), typeof(InterviewMonitorView),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyPropertyKey HoverPhotoIdKey =
        DependencyProperty.RegisterReadOnly(nameof(HoverPhotoId), typeof(long?), typeof(InterviewMonitorView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Foto del tramo bajo el cursor; el control la usa para su información.</summary>
    public static readonly DependencyProperty HoverPhotoIdProperty = HoverPhotoIdKey.DependencyProperty;

    private readonly Dictionary<string, FormattedText> _axisLabels = new();
    private readonly ToolTip _toolTip = new() { Placement = PlacementMode.MousePoint, StaysOpen = true };
    private IReadOnlyList<InterviewPhotoEvent>? _segmentsPhotos;
    private IReadOnlyList<MonitorSegment> _segments = Array.Empty<MonitorSegment>();
    private long _segmentsDuration = -1;
    private float[] _peaks = Array.Empty<float>();
    private Brush? _cutBrush;
    private Brush? _axisBrush;
    private Brush? _labelBrush;
    private Pen? _solidCutPen;
    private Pen? _dashedCutPen;
    private Pen? _axisPen;
    private Pen? _hatchPen;
    private Typeface? _typeface;
    private double _labelPixelsPerDip = -1;

    /// <summary>Crea el monitor de dibujo.</summary>
    public InterviewMonitorView()
    {
        ClipToBounds = true;
        ToolTip = _toolTip;
    }

    /// <summary>Onda de la sesión.</summary>
    public LiveWaveform? Waveform
    {
        get => (LiveWaveform?)GetValue(WaveformProperty);
        set => SetValue(WaveformProperty, value);
    }

    /// <summary>Cambios de foto.</summary>
    public IReadOnlyList<InterviewPhotoEvent>? Photos
    {
        get => (IReadOnlyList<InterviewPhotoEvent>?)GetValue(PhotosProperty);
        set => SetValue(PhotosProperty, value);
    }

    /// <summary>Borde izquierdo visible.</summary>
    public long StartMs
    {
        get => (long)GetValue(StartMsProperty);
        set => SetValue(StartMsProperty, value);
    }

    /// <summary>Ancho visible.</summary>
    public long SpanMs
    {
        get => (long)GetValue(SpanMsProperty);
        set => SetValue(SpanMsProperty, value);
    }

    /// <summary>Duración grabada.</summary>
    public long DurationMs
    {
        get => (long)GetValue(DurationMsProperty);
        set => SetValue(DurationMsProperty, value);
    }

    /// <summary>Foto del tramo bajo el cursor.</summary>
    public long? HoverPhotoId => (long?)GetValue(HoverPhotoIdProperty);

    /// <summary>Tramos cacheados de la sesión: se recalculan solo al cambiar fotos o duración.</summary>
    internal IReadOnlyList<MonitorSegment> CurrentSegments =>
        GetSegmentsCached(Math.Max(0, DurationMs));

    /// <summary>Alto de una barra para un pico de 0 a 1, con la escala logarítmica del contrato.</summary>
    public static double BarHeight(float peak, double maxHeight)
    {
        // Decisión del contrato: por debajo de -54 dB no se pinta (0 px), aunque haya señal.
        if (peak <= 0 || maxHeight <= 0 || peak <= FloorPeak)
            return 0;

        double db = 20 * Math.Log10(peak);
        if (db <= FloorDb)
            return 0;

        double normalized = Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
        return Math.Max(1, Math.Min(maxHeight, normalized * maxHeight));
    }

    /// <summary>
    /// Paso «bonito» del eje de tiempo para que haya entre 4 y 10 marcas en el ancho dado.
    /// </summary>
    public static long TickStepMs(long spanMs, double width)
    {
        if (spanMs <= 0)
            return TickStepsMs[0];

        int target = Math.Clamp((int)Math.Round(width / 150.0), 4, 10);
        long best = TickStepsMs[0];
        int bestDistance = int.MaxValue;
        foreach (long step in TickStepsMs)
        {
            long count = spanMs / step;
            if (count < 4 || count > 10)
                continue;

            int distance = Math.Abs((int)count - target);
            if (distance < bestDistance)
            {
                best = step;
                bestDistance = distance;
            }
        }

        if (bestDistance != int.MaxValue)
            return best;

        // Fuera de los escalones previstos: el primero que no pase de 10 marcas.
        foreach (long step in TickStepsMs)
        {
            if (spanMs / step <= 10)
                return step;
        }

        return TickStepsMs[^1];
    }

    /// <summary>
    /// Tramos de la sesión a partir de los cambios de foto, incluidos los huecos sin foto.
    /// </summary>
    internal static IReadOnlyList<MonitorSegment> GetSegments(
        IReadOnlyList<InterviewPhotoEvent>? photos, long durationMs)
    {
        var segments = new List<MonitorSegment>();
        long duration = Math.Max(0, durationMs);
        long cursor = 0;

        if (photos is not null)
        {
            for (int index = 0; index < photos.Count; index++)
            {
                InterviewPhotoEvent photo = photos[index];
                long start = Math.Clamp(photo.Ms, cursor, duration);
                if (start > cursor)
                    segments.Add(new MonitorSegment(cursor, start, null, null, segments.Count));

                long next = index + 1 < photos.Count
                    ? Math.Clamp(photos[index + 1].Ms, start, duration)
                    : duration;

                if (next > start)
                {
                    segments.Add(new MonitorSegment(start, next, photo.PhotoId, photo.RelPath, segments.Count));
                }

                cursor = Math.Max(cursor, next);
                if (cursor >= duration)
                    break;
            }
        }

        if (cursor < duration)
            segments.Add(new MonitorSegment(cursor, duration, null, null, segments.Count));

        return segments;
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        Brush sunken = Brush("Argos.Brush.Sunken", Brushes.Black);
        Brush accent = Brush("Argos.Brush.Audio.Accent", Brushes.Goldenrod);
        Brush danger = Brush("Argos.Brush.Danger", Brushes.Red);
        Brush textPrimary = Brush("Argos.Brush.TextPrimary", Brushes.White);
        Brush textSecondary = Brush("Argos.Brush.TextSecondary", Brushes.Gray);
        EnsureDrawingResources(textPrimary, textSecondary);

        dc.DrawRectangle(sunken, null, new Rect(0, 0, width, height));

        long duration = Math.Max(0, DurationMs);
        long span = Math.Max(1, SpanMs);
        long start = StartMs;
        IReadOnlyList<MonitorSegment> segments = GetSegmentsCached(duration);

        DrawSegments(dc, segments, start, span, width, height, textPrimary, textSecondary);
        DrawCenterLine(dc, duration, start, span, width);
        DrawWaveform(dc, start, span, width, accent, danger);
        DrawCuts(dc, segments, start, span, width, height);
        DrawLive(dc, duration, start, span, width, height, danger);
        DrawAxis(dc, start, span, duration, width, textSecondary);
    }

    private void DrawSegments(DrawingContext dc, IReadOnlyList<MonitorSegment> segments,
        long start, long span, double width, double height, Brush textPrimary, Brush textSecondary)
    {
        foreach (MonitorSegment segment in segments)
        {
            double left = X(segment.StartMs, start, span, width);
            double right = X(segment.EndMs, start, span, width);
            double segmentWidth = Math.Max(0, right - left);
            if (segmentWidth <= 0)
                continue;

            var rect = new Rect(left, 0, segmentWidth, height);
            if (segment.PhotoId is null)
            {
                DrawHatch(dc, rect);
            }
            else if (segment.Index % 2 == 1)
            {
                dc.PushOpacity(0.04);
                dc.DrawRectangle(textPrimary, null, rect);
                dc.Pop();
            }

            if (HoverPhotoId is long hovered && segment.PhotoId == hovered)
            {
                dc.PushOpacity(0.06);
                dc.DrawRectangle(textPrimary, null, rect);
                dc.Pop();
            }
        }
    }

    private void DrawHatch(DrawingContext dc, Rect rect)
    {
        if (_hatchPen is null || rect.Width <= 0 || rect.Height <= 0)
            return;

        var clip = new RectangleGeometry(rect);
        FreezeIfPossible(clip);
        dc.PushClip(clip);
        dc.PushOpacity(0.15);
        for (double x = rect.Left - rect.Height; x < rect.Right; x += HatchSpacing)
            dc.DrawLine(_hatchPen, new Point(x, rect.Bottom), new Point(x + rect.Height, rect.Top));
        dc.Pop();
        dc.Pop();
    }

    private void DrawCenterLine(DrawingContext dc, long duration, long start, long span, double width)
    {
        if (_axisPen is null || duration <= start)
            return;

        double right = X(Math.Min(duration, start + span), start, span, width);
        if (right <= 0)
            return;

        double y = ThumbnailBandHeight + WaveHeight / 2;
        dc.PushOpacity(CentralLineOpacity);
        dc.DrawLine(_axisPen, new Point(0, y), new Point(right, y));
        dc.Pop();
    }

    private void DrawWaveform(DrawingContext dc, long start, long span, double width,
        Brush accent, Brush danger)
    {
        LiveWaveform? waveform = Waveform;
        if (waveform is null)
            return;

        int bars = WaveformGeometry.BarCount(width);
        if (bars == 0)
            return;

        if (_peaks.Length != bars)
            _peaks = new float[bars];
        waveform.Fill(start, start + span, _peaks);

        double center = ThumbnailBandHeight + WaveHeight / 2;
        for (int index = 0; index < bars; index++)
        {
            float peak = _peaks[index];
            if (peak <= 0)
                continue;

            double x = index * (WaveformGeometry.BarWidth + WaveformGeometry.BarGap);
            bool clipped = peak >= LiveWaveform.ClipThreshold;
            double barHeight = clipped ? WaveHeight : BarHeight(peak, WaveHeight);
            double top = center - barHeight / 2;
            dc.DrawRectangle(clipped ? danger : accent, null,
                new Rect(x, top, WaveformGeometry.BarWidth, barHeight));
        }
    }

    private void DrawCuts(DrawingContext dc, IReadOnlyList<MonitorSegment> segments,
        long start, long span, double width, double height)
    {
        if (_solidCutPen is null || _dashedCutPen is null)
            return;

        foreach (MonitorSegment segment in segments)
        {
            if (segment.Index == 0)
                continue;

            double x = X(segment.StartMs, start, span, width);
            if (x < 0 || x > width)
                continue;

            dc.PushOpacity(0.55);
            bool shortSegment = segment.EndMs - segment.StartMs < MinSegmentMs;
            dc.DrawLine(shortSegment ? _dashedCutPen : _solidCutPen, new Point(x, 0), new Point(x, height));
            dc.Pop();
        }
    }

    private static void DrawLive(DrawingContext dc, long duration, long start, long span,
        double width, double height, Brush danger)
    {
        if (duration < start || duration > start + span)
            return;

        double x = X(duration, start, span, width);
        double opacity = 0.4 + 0.6 * (0.5 + 0.5 * Math.Sin(2 * Math.PI * (Clock.Elapsed.TotalMilliseconds % 1000) / 1000));
        dc.PushOpacity(opacity);
        dc.DrawRectangle(danger, null, new Rect(x - 1, 0, 2, height));
        dc.DrawEllipse(danger, null, new Point(x, 6), 3, 3);
        dc.Pop();
    }

    private void DrawAxis(DrawingContext dc, long start, long span, long duration,
        double width, Brush textSecondary)
    {
        if (_axisPen is null)
            return;

        long step = TickStepMs(span, width);
        long first = (start / step + (start % step == 0 ? 0 : 1)) * step;
        long last = Math.Min(start + span, Math.Max(0, duration));
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (long ms = first; ms <= last; ms += step)
        {
            double x = X(ms, start, span, width);
            if (x < 0 || x > width)
                continue;

            dc.DrawLine(_axisPen, new Point(x, AxisTop), new Point(x, AxisTop + 4));
            FormattedText text = AxisLabel(FormatClock(ms), textSecondary, pixelsPerDip);
            double left = Math.Min(x + 3, Math.Max(0, width - text.Width - 2));
            double top = AxisTop + (AxisHeight - text.Height) / 2;
            dc.DrawText(text, new Point(left, Math.Max(AxisTop, top)));
        }
    }

    private FormattedText AxisLabel(string text, Brush brush, double pixelsPerDip)
    {
        if (!ReferenceEquals(_labelBrush, brush) || Math.Abs(_labelPixelsPerDip - pixelsPerDip) > 0.001)
        {
            _axisLabels.Clear();
            _labelBrush = brush;
            _labelPixelsPerDip = pixelsPerDip;
        }

        if (_axisLabels.TryGetValue(text, out FormattedText? label))
            return label;

        if (_axisLabels.Count >= MaxCachedLabels)
            _axisLabels.Clear();

        _typeface ??= new Typeface(
            TryFindResource("Argos.Font.Text") as FontFamily ?? new FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface, AxisFontSize, brush, pixelsPerDip);
        _axisLabels[text] = label;
        return label;
    }

    private void EnsureDrawingResources(Brush textPrimary, Brush textSecondary)
    {
        if (!ReferenceEquals(_cutBrush, textPrimary))
        {
            _cutBrush = textPrimary;
            _solidCutPen = CreatePen(textPrimary, null);
            _dashedCutPen = CreatePen(textPrimary, new DashStyle(new double[] { 2, 2 }, 0));
        }

        if (!ReferenceEquals(_axisBrush, textSecondary))
        {
            _axisBrush = textSecondary;
            _axisPen = CreatePen(textSecondary, null);
            _hatchPen = CreatePen(textSecondary, null);
        }
    }

    private static Pen CreatePen(Brush brush, DashStyle? dashStyle)
    {
        var pen = new Pen(brush, 1);
        if (dashStyle is not null)
        {
            FreezeIfPossible(dashStyle);
            pen.DashStyle = dashStyle;
        }

        FreezeIfPossible(pen);
        return pen;
    }

    /// <summary>HighContrast usa pinceles con Color por DynamicResource: no siempre se pueden congelar.</summary>
    private static void FreezeIfPossible(Freezable value)
    {
        if (value.CanFreeze)
            value.Freeze();
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (SpanMs <= 0 || ActualWidth <= 0)
            return;

        Point point = e.GetPosition(this);
        long time = StartMs + (long)(Math.Clamp(point.X / ActualWidth, 0, 1) * SpanMs);
        MonitorSegment? segment = FindSegment(time);
        SetValue(HoverPhotoIdKey, segment?.PhotoId);
        if (segment is null)
        {
            _toolTip.IsOpen = false;
        }
        else
        {
            _toolTip.Content = Tooltip(segment.Value);
        }
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetValue(HoverPhotoIdKey, null);
        _toolTip.IsOpen = false;
    }

    /// <summary>Abre el tooltip del tramo en el punto indicado; lo usa el clic sin arrastre.</summary>
    internal void ShowTooltipAt(double x)
    {
        if (SpanMs <= 0 || ActualWidth <= 0)
            return;

        long time = StartMs + (long)(Math.Clamp(x / ActualWidth, 0, 1) * SpanMs);
        MonitorSegment? segment = FindSegment(time);
        if (segment is null)
        {
            _toolTip.IsOpen = false;
            return;
        }

        _toolTip.Content = Tooltip(segment.Value);
        _toolTip.PlacementTarget = this;
        _toolTip.Placement = PlacementMode.MousePoint;
        _toolTip.IsOpen = true;
    }

    private MonitorSegment? FindSegment(long time)
    {
        foreach (MonitorSegment segment in GetSegmentsCached(Math.Max(0, DurationMs)))
        {
            if (time >= segment.StartMs && time < segment.EndMs)
                return segment;
        }

        return null;
    }

    private IReadOnlyList<MonitorSegment> GetSegmentsCached(long duration)
    {
        if (!ReferenceEquals(_segmentsPhotos, Photos) || _segmentsDuration != duration)
        {
            _segments = GetSegments(Photos, duration);
            _segmentsPhotos = Photos;
            _segmentsDuration = duration;
        }

        return _segments;
    }

    private static string Tooltip(MonitorSegment segment)
    {
        string name = segment.PhotoId is null
            ? "Sin foto: el audio va a sin-foto"
            : Path.GetFileName(segment.RelPath) is { Length: > 0 } file ? file : "Foto sin nombre";
        long seconds = Math.Max(0, (segment.EndMs - segment.StartMs) / 1000);
        return $"{name} · desde {FormatClock(segment.StartMs)} · {seconds} s";
    }

    private static string FormatClock(long ms)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private static double X(long ms, long start, long span, double width) =>
        span <= 0 || width <= 0 ? 0 : (ms - start) * width / span;

    private Brush Brush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;

    /// <summary>Un tramo de la sesión: una foto (o el hueco sin foto) entre dos cambios.</summary>
    internal readonly record struct MonitorSegment(
        long StartMs, long EndMs, long? PhotoId, string? RelPath, int Index);
}
