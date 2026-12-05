using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Argos.Core.Model;

namespace Argos.App.Viewer;

/// <summary>
/// Lienzo que muestra la imagen ajustada con zoom y desplazamiento y dibuja las caras encima.
/// Rueda para acercar alrededor del puntero, doble clic para alternar ajustar/100 %, arrastrar
/// para desplazar y Mayús + arrastrar para dibujar una cara nueva.
/// </summary>
public sealed class ZoomPanImage : Canvas
{
    private const double MinZoom = 1;
    private const double MaxZoomPercent = 800;
    private const double ActualSizePercent = 100;
    private const double ZoomStep = 1.25;

    private readonly Image _image = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    private readonly FaceOverlay _overlay = new();
    private readonly Rectangle _drawRect = new()
    {
        Stroke = Brushes.White,
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 4, 3 },
        Fill = Brushes.Transparent,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
    };

    private double _scale = 1;
    private double _zoom = MinZoom;
    private double _left;
    private double _top;
    private double _width;
    private double _height;
    private bool _fullResolutionRequested;

    private bool _panning;
    private Point _panStart;
    private double _panLeft;
    private double _panTop;

    private bool _selecting;
    private Point _selectStart;

    /// <summary>Crea el lienzo con su imagen y su capa de caras.</summary>
    public ZoomPanImage()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        Children.Add(_image);
        Children.Add(_drawRect);
        Children.Add(_overlay);

        _overlay.FaceClicked += (_, face) => SelectedFace = face;
        _overlay.FaceInvoked += (_, face) => FaceInvoked?.Invoke(this, face);
        _overlay.FaceMoved += (_, e) => FaceMoved?.Invoke(this, e);
        _overlay.SelectedFaceChanged += (_, _) =>
        {
            if (!ReferenceEquals(SelectedFace, _overlay.SelectedFace))
                SelectedFace = _overlay.SelectedFace;
        };

        SizeChanged += (_, _) => OnSizeChanged();
        Loaded += (_, _) => OnSizeChanged();
        MouseWheel += OnWheel;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
    }

    /// <summary>Imagen que se muestra.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ZoomPanImage), new PropertyMetadata(null, OnSourceChanged));

    /// <summary>Caras que se dibujan.</summary>
    public static readonly DependencyProperty FacesProperty = DependencyProperty.Register(
        nameof(Faces), typeof(IEnumerable), typeof(ZoomPanImage), new PropertyMetadata(null, OnFacesChanged));

    /// <summary>Mostrar las caras.</summary>
    public static readonly DependencyProperty ShowFacesProperty = DependencyProperty.Register(
        nameof(ShowFaces), typeof(bool), typeof(ZoomPanImage), new PropertyMetadata(false, OnPropagate));

    /// <summary>Cara seleccionada.</summary>
    public static readonly DependencyProperty SelectedFaceProperty = DependencyProperty.Register(
        nameof(SelectedFace), typeof(FaceBoxViewModel), typeof(ZoomPanImage), new PropertyMetadata(null, OnSelectedFaceChanged));

    /// <summary>Hay edición permitida (dibujar).</summary>
    public static readonly DependencyProperty CanEditProperty = DependencyProperty.Register(
        nameof(CanEdit), typeof(bool), typeof(ZoomPanImage), new PropertyMetadata(false, OnPropagate));

    /// <summary>Se ha dibujado una cara nueva (coordenadas normalizadas de pantalla).</summary>
    public event EventHandler<NormRect>? ManualFaceDrawn;

    /// <summary>Doble clic en una cara (nombrar).</summary>
    public event EventHandler<FaceBoxViewModel>? FaceInvoked;

    /// <summary>Se ha arrastrado una cara a otra posición.</summary>
    public event EventHandler<FaceMoveEventArgs>? FaceMoved;

    /// <summary>Cambió el zoom (porcentaje).</summary>
    public event EventHandler<double>? ZoomChanged;

    /// <summary>La rueda pide pasar de foto (−1 anterior, +1 siguiente) cuando la imagen está ajustada.</summary>
    public event EventHandler<int>? NavigateRequested;

    /// <summary>El zoom ha superado el 100 %: conviene cargar la imagen a resolución completa.</summary>
    public event EventHandler? FullResolutionRequested;

    /// <summary>Imagen mostrada.</summary>
    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Caras a dibujar.</summary>
    public IEnumerable? Faces
    {
        get => (IEnumerable?)GetValue(FacesProperty);
        set => SetValue(FacesProperty, value);
    }

    /// <summary>Mostrar caras.</summary>
    public bool ShowFaces
    {
        get => (bool)GetValue(ShowFacesProperty);
        set => SetValue(ShowFacesProperty, value);
    }

    /// <summary>Cara seleccionada.</summary>
    public FaceBoxViewModel? SelectedFace
    {
        get => (FaceBoxViewModel?)GetValue(SelectedFaceProperty);
        set => SetValue(SelectedFaceProperty, value);
    }

    /// <summary>Hay edición permitida.</summary>
    public bool CanEdit
    {
        get => (bool)GetValue(CanEditProperty);
        set => SetValue(CanEditProperty, value);
    }

    /// <summary>Porcentaje de zoom actual (100 = píxel a píxel).</summary>
    public double ZoomPercent => _width > 0 && _scale > 0 ? _zoom * _scale * 100 : 100;

    /// <summary>Está ajustada a la ventana.</summary>
    public bool IsFit => Math.Abs(_zoom - MinZoom) < 0.001;

    /// <summary>Ajusta la imagen a la ventana.</summary>
    public void FitToWindow()
    {
        _zoom = MinZoom;
        ComputeFit();
        CenterImage();
        ApplyLayout();
        RaiseZoomChanged();
    }

    /// <summary>Amplía alrededor del centro.</summary>
    public void ZoomIn() => ZoomAt(CurrentCenter(), ZoomStep);

    /// <summary>Reduce alrededor del centro.</summary>
    public void ZoomOut() => ZoomAt(CurrentCenter(), 1 / ZoomStep);

    /// <summary>Alterna entre ajustar y 100 %.</summary>
    public void ToggleActualSize()
    {
        if (IsFit)
            GotoActualSize(CurrentCenter());
        else
            FitToWindow();
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (ZoomPanImage)d;
        control._image.Source = (ImageSource?)e.NewValue;
        control._zoom = MinZoom;
        control._fullResolutionRequested = false;
        control.ComputeFit();
        control.CenterImage();
        control.ApplyLayout();
        control.RaiseZoomChanged();
    }

    private static void OnFacesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ZoomPanImage)d)._overlay.Faces = (IEnumerable?)e.NewValue;

    private static void OnPropagate(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (ZoomPanImage)d;
        control._overlay.ShowFaces = control.ShowFaces;
        control._overlay.CanEdit = control.CanEdit;
    }

    private static void OnSelectedFaceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ZoomPanImage)d)._overlay.SelectedFace = (FaceBoxViewModel?)e.NewValue;

    private void OnSizeChanged()
    {
        _overlay.Width = ActualWidth;
        _overlay.Height = ActualHeight;
        _drawRect.Width = 0;
        ComputeFit();
        CenterImage();
        ApplyLayout();
    }

    private void ComputeFit()
    {
        if (_image.Source is not BitmapSource source || ActualWidth <= 0 || ActualHeight <= 0
            || source.PixelWidth <= 0 || source.PixelHeight <= 0)
        {
            _scale = 1;
            return;
        }

        _scale = Math.Min(ActualWidth / source.PixelWidth, ActualHeight / source.PixelHeight);
    }

    private void CenterImage()
    {
        _width = BaseWidth * _zoom;
        _height = BaseHeight * _zoom;
        _left = (ActualWidth - _width) / 2;
        _top = (ActualHeight - _height) / 2;
    }

    private double BaseWidth => _image.Source is BitmapSource source ? source.PixelWidth * _scale : 0;

    private double BaseHeight => _image.Source is BitmapSource source ? source.PixelHeight * _scale : 0;

    /// <summary>Zoom máximo expresado como múltiplo del ajuste para no superar el 800 % real.</summary>
    private double MaxZoom => _scale > 0
        ? Math.Max(MinZoom, MaxZoomPercent / (ActualSizePercent * _scale))
        : MaxZoomPercent / ActualSizePercent;

    private void ApplyLayout()
    {
        _width = BaseWidth * _zoom;
        _height = BaseHeight * _zoom;
        ClampPan();

        _image.Width = _width;
        _image.Height = _height;
        SetLeft(_image, _left);
        SetTop(_image, _top);

        _overlay.ImageRect = new Rect(_left, _top, _width, _height);
        _overlay.ShowFaces = ShowFaces;
        _overlay.CanEdit = CanEdit;
        _overlay.SelectedFace = SelectedFace;
    }

    private void ClampPan()
    {
        if (_width <= ActualWidth)
            _left = (ActualWidth - _width) / 2;
        else
            _left = Math.Clamp(_left, ActualWidth - _width, 0);

        if (_height <= ActualHeight)
            _top = (ActualHeight - _height) / 2;
        else
            _top = Math.Clamp(_top, ActualHeight - _height, 0);
    }

    private Point CurrentCenter() => new(ActualWidth / 2, ActualHeight / 2);

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0)
            return;

        // Sin Ctrl y con la imagen ajustada, la rueda pasa de foto en lugar de ampliar.
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && IsFit)
        {
            NavigateRequested?.Invoke(this, e.Delta > 0 ? -1 : 1);
            e.Handled = true;
            return;
        }

        double factor = e.Delta > 0 ? ZoomStep : 1 / ZoomStep;
        ZoomAt(e.GetPosition(this), factor);
        e.Handled = true;
    }

    private void ZoomAt(Point center, double factor)
    {
        if (_image.Source is null || _width <= 0 || _height <= 0)
            return;

        double target = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(target - _zoom) < 1e-6)
            return;

        double relativeX = (center.X - _left) / _width;
        double relativeY = (center.Y - _top) / _height;

        _zoom = target;
        _width = BaseWidth * _zoom;
        _height = BaseHeight * _zoom;
        _left = center.X - relativeX * _width;
        _top = center.Y - relativeY * _height;
        ApplyLayout();
        RaiseZoomChanged();
    }

    private void GotoActualSize(Point center)
    {
        if (_scale <= 0)
            return;

        _zoom = Math.Clamp(1 / _scale, MinZoom, MaxZoom);
        _width = BaseWidth * _zoom;
        _height = BaseHeight * _zoom;
        _left = center.X - _width / 2;
        _top = center.Y - _height / 2;
        ApplyLayout();
        RaiseZoomChanged();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();

        if (e.ClickCount >= 2 && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            ToggleActualSize();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && CanEdit && ShowFaces)
        {
            _selecting = true;
            _selectStart = e.GetPosition(this);
            _drawRect.Visibility = Visibility.Visible;
            _drawRect.Width = 0;
            _drawRect.Height = 0;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        _panning = true;
        _panStart = e.GetPosition(this);
        _panLeft = _left;
        _panTop = _top;
        Cursor = Cursors.SizeAll;
        CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_selecting)
        {
            Point current = e.GetPosition(this);
            UpdateDrawRect(_selectStart, current);
            return;
        }

        if (_panning && e.LeftButton == MouseButtonState.Pressed)
        {
            Point current = e.GetPosition(this);
            _left = _panLeft + (current.X - _panStart.X);
            _top = _panTop + (current.Y - _panStart.Y);
            ApplyLayout();
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_selecting)
        {
            _selecting = false;
            _drawRect.Visibility = Visibility.Collapsed;
            ReleaseMouseCapture();
            Point end = e.GetPosition(this);
            if (TryToNormRect(_selectStart, end, out NormRect rect))
                ManualFaceDrawn?.Invoke(this, rect);
            e.Handled = true;
            return;
        }

        if (_panning)
        {
            _panning = false;
            Cursor = Cursors.Arrow;
            ReleaseMouseCapture();
        }
    }

    private void UpdateDrawRect(Point start, Point end)
    {
        Point clippedStart = ClampToImage(start);
        Point clippedEnd = ClampToImage(end);
        double left = Math.Min(clippedStart.X, clippedEnd.X);
        double top = Math.Min(clippedStart.Y, clippedEnd.Y);
        _drawRect.Width = Math.Abs(clippedEnd.X - clippedStart.X);
        _drawRect.Height = Math.Abs(clippedEnd.Y - clippedStart.Y);
        SetLeft(_drawRect, left);
        SetTop(_drawRect, top);
    }

    private Point ClampToImage(Point point) => new(
        Math.Clamp(point.X, _left, _left + _width),
        Math.Clamp(point.Y, _top, _top + _height));

    private bool TryToNormRect(Point start, Point end, out NormRect rect)
    {
        rect = default;
        if (_width <= 0 || _height <= 0)
            return false;

        Point a = ClampToImage(start);
        Point b = ClampToImage(end);
        double x = (Math.Min(a.X, b.X) - _left) / _width;
        double y = (Math.Min(a.Y, b.Y) - _top) / _height;
        double w = Math.Abs(b.X - a.X) / _width;
        double h = Math.Abs(b.Y - a.Y) / _height;
        if (w < 0.01 || h < 0.01)
            return false;

        rect = new NormRect(x, y, w, h).Clamp();
        return true;
    }

    private void RaiseZoomChanged()
    {
        ZoomChanged?.Invoke(this, Math.Round(ZoomPercent));

        if (!_fullResolutionRequested && ZoomPercent > ActualSizePercent)
        {
            _fullResolutionRequested = true;
            FullResolutionRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
