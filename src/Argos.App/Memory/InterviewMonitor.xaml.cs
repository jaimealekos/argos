using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Audio;

namespace Argos.App.Memory;

/// <summary>
/// Monitor de la grabación en la vista previa (tarea 163, módulo 4): cabecera con tiempo y señal,
/// dibujo de la sesión, miniaturas de los cortes y gestos de zoom y desplazamiento.
/// </summary>
public partial class InterviewMonitor : UserControl
{
    private const int RefreshMilliseconds = 33;
    private const int SignalMilliseconds = 250;
    private const float SignalPeak = 0.01f; // -40 dB
    private const long SignalWindowMs = 3000;
    private const double ZoomInFactor = 0.8;
    private const double ZoomOutFactor = 1.25;
    private const double PanFraction = 0.1;
    private const double ThumbnailMinPixels = 30;
    private const double ThumbnailSize = 24;
    private const double ThumbnailFrame = 26;
    private const double ThumbnailCorner = 3;
    private const double ThumbnailRightGap = 3;
    private const double ThumbnailTop = 1;
    private const double DragThreshold = 4;

    private sealed class ThumbnailEntry
    {
        public required Border Border { get; init; }

        public long Generation { get; set; }
    }

    private readonly Dictionary<(long PhotoId, long StartMs), ThumbnailEntry> _thumbnails = new();
    private readonly List<(long PhotoId, long StartMs)> _staleThumbnails = new();
    private readonly HashSet<long> _photoIds = new();
    private DispatcherTimer? _timer;
    private InterviewMonitorViewport _viewport = new();
    private InterviewController? _controller;
    private ThumbnailLoader? _loader;
    private IReadOnlyList<InterviewPhotoEvent> _photos = Array.Empty<InterviewPhotoEvent>();
    private IReadOnlyList<InterviewPhotoEvent>? _countPhotos;
    private int _photoCount;
    private long _durationMs;
    private long _thumbnailGeneration;
    private DateTime _lastSignalCheckUtc = DateTime.MinValue;
    private Point? _dragStart;
    private long _dragStartMs;
    private bool _dragging;
    private LiveWaveform? _lastWaveform;
    private bool _subscribed;

    /// <summary>Crea el monitor.</summary>
    public InterviewMonitor()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateTimer();
        MonitorView.SizeChanged += (_, _) => UpdateThumbnails();
    }

    /// <summary>Cargador de miniaturas de la colección (el mismo de la rejilla).</summary>
    public ThumbnailLoader? Loader
    {
        get => _loader;
        set
        {
            _loader = value;
            foreach (ThumbnailEntry entry in _thumbnails.Values)
            {
                if (entry.Border.Child is AsyncImage image)
                    image.Loader = value;
            }
        }
    }

    /// <summary>Solo pruebas visuales: pinta una sesión concreta sin depender del controlador.</summary>
    internal void ShowPreview(LiveWaveform waveform, IReadOnlyList<InterviewPhotoEvent> photos, string elapsed)
    {
        StopTimer();
        _durationMs = waveform.DurationMs;
        _photos = photos;
        _viewport = new InterviewMonitorViewport();
        _viewport.ShowWholeSession(_durationMs);
        _lastSignalCheckUtc = DateTime.MinValue;
        ElapsedRun.Text = elapsed;
        Apply(_durationMs, waveform, photos);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeController();
        LiveWaveform? waveform = _controller?.LiveWaveform;
        if (_controller?.IsRecording == true && !ReferenceEquals(waveform, _lastWaveform))
        {
            _lastWaveform = waveform;
            ResetViewport();
        }

        UpdateTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeController();
        StopTimer();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnsubscribeController();
        _controller = e.NewValue as InterviewController;
        if (IsLoaded)
        {
            SubscribeController();
            if (_controller?.IsRecording == true)
                ResetViewport();
        }

        UpdateTimer();
    }

    private void SubscribeController()
    {
        if (_subscribed || _controller is null)
            return;

        _controller.PropertyChanged += OnControllerPropertyChanged;
        _controller.SessionPhotosChanged += OnSessionPhotosChanged;
        _subscribed = true;
    }

    private void UnsubscribeController()
    {
        if (!_subscribed || _controller is null)
            return;

        _controller.PropertyChanged -= OnControllerPropertyChanged;
        _controller.SessionPhotosChanged -= OnSessionPhotosChanged;
        _subscribed = false;
    }

    private void OnControllerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InterviewController.IsRecording))
        {
            if (_controller?.IsRecording == true)
            {
                _lastWaveform = null;
                ResetViewport();
            }
            else
            {
                StopTimer();
            }
        }

        UpdateTimer();
    }

    private void OnSessionPhotosChanged(object? sender, EventArgs e)
    {
        // Oculto no se pinta; al volver a verse, UpdateTimer refresca con la lista actual.
        if (IsVisible)
            RefreshFrame();
    }

    private void ResetViewport()
    {
        _viewport = new InterviewMonitorViewport();
        _lastSignalCheckUtc = DateTime.MinValue;
    }

    private void UpdateTimer()
    {
        bool needed = IsVisible && _controller?.IsRecording == true;
        if (needed)
        {
            if (_timer is not null)
                return;

            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(RefreshMilliseconds),
            };
            _timer.Tick += OnTick;
            _timer.Start();
            RefreshFrame();
        }
        else
        {
            StopTimer();
        }
    }

    private void StopTimer()
    {
        if (_timer is null)
            return;

        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    private void OnTick(object? sender, EventArgs e) => RefreshFrame();

    private void RefreshFrame()
    {
        if (_controller is not { IsRecording: true } controller)
        {
            StopTimer();
            return;
        }

        if (controller.LiveWaveform is not { } waveform)
            return;

        long duration = waveform.DurationMs;
        _viewport.Update(duration);
        Apply(duration, waveform, controller.SessionPhotos);
    }

    private void Apply(long duration, LiveWaveform waveform, IReadOnlyList<InterviewPhotoEvent> photos)
    {
        _durationMs = duration;
        _photos = photos;
        _lastWaveform = waveform;

        MonitorView.Waveform = waveform;
        MonitorView.Photos = photos;
        MonitorView.StartMs = _viewport.StartMs;
        MonitorView.SpanMs = _viewport.SpanMs;
        MonitorView.DurationMs = duration;

        UpdateThumbnails();
        UpdateHeader(waveform, duration, photos);
    }

    private void UpdateHeader(LiveWaveform waveform, long duration, IReadOnlyList<InterviewPhotoEvent> photos)
    {
        PhotoCountText.Text = PhotoCount(photos) == 1 ? "· 1 foto" : $"· {PhotoCount(photos)} fotos";
        LiveButton.Visibility = _viewport.Mode == MonitorFollowMode.Manual ? Visibility.Visible : Visibility.Collapsed;
        UpdateSignal(waveform, duration);
    }

    private int PhotoCount(IReadOnlyList<InterviewPhotoEvent> photos)
    {
        if (!ReferenceEquals(_countPhotos, photos))
        {
            _photoIds.Clear();
            foreach (InterviewPhotoEvent photo in photos)
            {
                if (photo.PhotoId is long id)
                    _photoIds.Add(id);
            }

            _photoCount = _photoIds.Count;
            _countPhotos = photos;
        }

        return _photoCount;
    }

    private void UpdateSignal(LiveWaveform waveform, long duration)
    {
        DateTime now = DateTime.UtcNow;
        if (now - _lastSignalCheckUtc < TimeSpan.FromMilliseconds(SignalMilliseconds))
            return;

        _lastSignalCheckUtc = now;
        long from = Math.Max(0, duration - SignalWindowMs);
        bool clipping = waveform.HasClipping(from, duration);
        float peak = waveform.PeakAt(from, duration);
        bool silent = _controller?.IsSilent == true;

        if (clipping)
        {
            SetSignal("Saturando", "Argos.Brush.Danger", "Argos.Brush.DangerSubtle");
        }
        else if (silent || peak < SignalPeak)
        {
            SetSignal("Sin señal", "Argos.Brush.Danger", "Argos.Brush.DangerSubtle");
        }
        else
        {
            SetSignal("Señal correcta", "Argos.Brush.Success", "Argos.Brush.SuccessSubtle");
        }
    }

    private void SetSignal(string text, string foregroundKey, string backgroundKey)
    {
        SignalText.Text = text;
        SignalText.Foreground = Brush(foregroundKey, Brushes.Gray);
        SignalPill.Background = Brush(backgroundKey, Brushes.Transparent);
    }

    private void UpdateThumbnails()
    {
        double width = MonitorView.ActualWidth;
        if (width <= 0 || _viewport.SpanMs <= 0)
            return;

        _thumbnailGeneration++;
        foreach (InterviewMonitorView.MonitorSegment segment in MonitorView.CurrentSegments)
        {
            if (segment.PhotoId is not long photoId)
                continue;
            if (segment.EndMs - segment.StartMs < InterviewAudioProcessor.MinSegmentMs)
                continue;

            long visibleStart = Math.Max(segment.StartMs, _viewport.StartMs);
            long visibleEnd = Math.Min(segment.EndMs, _viewport.EndMs);
            if (visibleEnd <= visibleStart)
                continue;

            double pixels = (visibleEnd - visibleStart) * width / _viewport.SpanMs;
            if (pixels < ThumbnailMinPixels)
                continue;

            double cutX = (segment.StartMs - _viewport.StartMs) * width / _viewport.SpanMs;
            double left = Math.Max(0, cutX) + ThumbnailRightGap;
            if (left > width - ThumbnailFrame)
                continue;

            var key = (photoId, segment.StartMs);
            if (_thumbnails.TryGetValue(key, out ThumbnailEntry? entry))
            {
                entry.Generation = _thumbnailGeneration;
            }
            else
            {
                var image = new AsyncImage
                {
                    Width = ThumbnailSize,
                    Height = ThumbnailSize,
                    Stretch = Stretch.UniformToFill,
                    PhotoId = photoId,
                    Loader = Loader,
                };
                var clip = new RectangleGeometry(
                    new Rect(0, 0, ThumbnailFrame, ThumbnailFrame), ThumbnailCorner, ThumbnailCorner);
                clip.Freeze();
                var border = new Border
                {
                    Width = ThumbnailFrame,
                    Height = ThumbnailFrame,
                    CornerRadius = new CornerRadius(ThumbnailCorner),
                    BorderThickness = new Thickness(1),
                    Clip = clip,
                    Child = image,
                };
                border.SetResourceReference(Border.BorderBrushProperty, "Argos.Brush.StrokeSubtle");
                entry = new ThumbnailEntry { Border = border, Generation = _thumbnailGeneration };
                _thumbnails.Add(key, entry);
                ThumbCanvas.Children.Add(border);
            }

            Canvas.SetLeft(entry.Border, left);
            Canvas.SetTop(entry.Border, ThumbnailTop);
        }

        _staleThumbnails.Clear();
        foreach (((long PhotoId, long StartMs) key, ThumbnailEntry entry) in _thumbnails)
        {
            if (entry.Generation != _thumbnailGeneration)
                _staleThumbnails.Add(key);
        }

        foreach ((long PhotoId, long StartMs) key in _staleThumbnails)
        {
            ThumbnailEntry entry = _thumbnails[key];
            ThumbCanvas.Children.Remove(entry.Border);
            _thumbnails.Remove(key);
        }
    }

    private void ShowWholeSession()
    {
        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        _viewport.ShowWholeSession(waveform.DurationMs);
        Apply(waveform.DurationMs, waveform, _controller.SessionPhotos);
    }

    private void GoLive()
    {
        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        _viewport.GoLive(waveform.DurationMs);
        Apply(waveform.DurationMs, waveform, _controller.SessionPhotos);
    }

    private void OnWholeSessionClick(object sender, RoutedEventArgs e) => ShowWholeSession();

    private void OnLiveClick(object sender, RoutedEventArgs e) => GoLive();

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => Zoom(ZoomOutFactor);

    private void OnZoomInClick(object sender, RoutedEventArgs e) => Zoom(ZoomInFactor);

    private void Zoom(double factor)
    {
        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        _viewport.ZoomAt(factor, 1, waveform.DurationMs);
        Apply(waveform.DurationMs, waveform, _controller.SessionPhotos);
    }

    private void OnMonitorWheel(object sender, MouseWheelEventArgs e)
    {
        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        long duration = waveform.DurationMs;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            long delta = (long)(_viewport.SpanMs * (e.Delta > 0 ? PanFraction : -PanFraction));
            _viewport.Pan(delta, duration);
        }
        else
        {
            double anchor = MonitorView.ActualWidth <= 0
                ? 1
                : Math.Clamp(e.GetPosition(MonitorView).X / MonitorView.ActualWidth, 0, 1);
            _viewport.ZoomAt(e.Delta > 0 ? ZoomInFactor : ZoomOutFactor, anchor, duration);
        }

        Apply(duration, waveform, _controller.SessionPhotos);
        e.Handled = true;
    }

    private void OnMonitorMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount >= 2)
        {
            ShowWholeSession();
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(MonitorView);
        _dragStartMs = _viewport.StartMs;
        _dragging = false;
        MonitorView.CaptureMouse();
        e.Handled = true;
    }

    private void OnMonitorMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point start)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStart = null;
            MonitorView.ReleaseMouseCapture();
            return;
        }

        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        Point point = e.GetPosition(MonitorView);
        double dx = point.X - start.X;
        double dy = point.Y - start.Y;
        if (!_dragging)
        {
            if (Math.Abs(dx) < DragThreshold && Math.Abs(dy) < DragThreshold)
                return;

            _dragging = true;
        }

        double width = Math.Max(1, MonitorView.ActualWidth);
        long offset = (long)(-dx / width * _viewport.SpanMs);
        long target = _dragStartMs + offset;
        _viewport.Pan(target - _viewport.StartMs, waveform.DurationMs);
        Apply(waveform.DurationMs, waveform, _controller.SessionPhotos);
        e.Handled = true;
    }

    private void OnMonitorMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
            return;

        bool dragged = _dragging;
        _dragStart = null;
        _dragging = false;
        MonitorView.ReleaseMouseCapture();
        if (!dragged)
            MonitorView.ShowTooltipAt(e.GetPosition(MonitorView).X);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_controller?.IsRecording != true || _controller.LiveWaveform is not { } waveform)
            return;

        long duration = waveform.DurationMs;
        switch (e.Key)
        {
            case Key.OemPlus:
            case Key.Add:
                _viewport.ZoomAt(ZoomInFactor, 1, duration);
                break;
            case Key.OemMinus:
            case Key.Subtract:
                _viewport.ZoomAt(ZoomOutFactor, 1, duration);
                break;
            case Key.Home:
                _viewport.ShowWholeSession(duration);
                break;
            case Key.End:
                _viewport.GoLive(duration);
                break;
            default:
                return;
        }

        Apply(duration, waveform, _controller.SessionPhotos);
        e.Handled = true;
    }

    private Brush Brush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
}
