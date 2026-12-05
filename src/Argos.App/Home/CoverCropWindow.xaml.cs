using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Imaging;

namespace Argos.App.Home;

/// <summary>
/// Diálogo de encuadre de la foto de portada (docs/DISENO.md §8.1): marco fijo con la proporción de la
/// zona de portada, zoom con rueda o barra y arrastre para mover. Devuelve el recorte normalizado.
/// </summary>
public partial class CoverCropWindow : Window
{
    /// <summary>Velo alrededor del marco, en unidades de pantalla.</summary>
    private const double PreviewMargin = 56;
    private const int EditorMaxLongSide = 2400;
    private const double WheelZoomStep = 1.1;
    private const double WheelDeltaUnit = 120.0;

    private readonly CoverViewport _viewport;
    private readonly double _frameWidth;
    private readonly double _frameHeight;
    private readonly Canvas _canvas;
    private readonly Image _photoImage;
    private double _scale;
    private double _offsetX;
    private double _offsetY;
    private Point _dragOrigin;
    private bool _dragging;
    private bool _ready;
    private bool _suppressZoom;

    /// <summary>Crea el diálogo para una foto y la proporción del marco.</summary>
    public CoverCropWindow(string imagePath, double aspect, CoverCrop? initial,
        string? title = null, string? description = null)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
            HeadingText.Text = title;
        }

        if (!string.IsNullOrWhiteSpace(description))
            DescriptionText.Text = description;

        (_frameWidth, _frameHeight) = FrameSize(aspect);
        Photo = ImageLoader.Load(imagePath, EditorMaxLongSide);
        _viewport = new CoverViewport(Photo.PixelWidth, Photo.PixelHeight, _frameWidth, _frameHeight);

        (_canvas, _photoImage) = BuildPreview();
        Restore(initial);

        ZoomSlider.Maximum = CoverViewport.MaxZoom;
        _ready = true;
        ApplyState();
    }

    /// <summary>Foto ya orientada que se está encuadrando.</summary>
    public BitmapSource Photo { get; }

    /// <summary>Recorte elegido; null hasta que se guarda.</summary>
    public CoverCrop? Crop { get; private set; }

    private static (double Width, double Height) FrameSize(double aspect)
    {
        (double width, double height) = HomeCover.FrameSize();
        Size frame = HomeCover.EditorFrameSize(
            aspect, SystemParameters.WorkArea.Size, new Size(width, height));
        return (frame.Width, frame.Height);
    }

    private (Canvas Canvas, Image PhotoImage) BuildPreview()
    {
        var canvas = new Canvas
        {
            Width = _frameWidth + PreviewMargin * 2,
            Height = _frameHeight + PreviewMargin * 2,
            ClipToBounds = true,
        };
        PreviewHost.Width = canvas.Width;
        PreviewHost.Height = canvas.Height;

        var image = new Image
        {
            Source = Photo,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        canvas.Children.Add(image);

        Brush veil = (Brush)FindResource("Argos.Brush.Viewer.Veil.Dark");
        AddVeil(canvas, veil, new Rect(0, 0, canvas.Width, PreviewMargin));
        AddVeil(canvas, veil, new Rect(0, PreviewMargin + _frameHeight, canvas.Width, PreviewMargin));
        AddVeil(canvas, veil, new Rect(0, PreviewMargin, PreviewMargin, _frameHeight));
        AddVeil(canvas, veil, new Rect(PreviewMargin + _frameWidth, PreviewMargin, PreviewMargin, _frameHeight));

        var frame = new Border
        {
            Width = _frameWidth,
            Height = _frameHeight,
            BorderBrush = (Brush)FindResource("Argos.Brush.Overlay.Ring"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(frame, PreviewMargin);
        Canvas.SetTop(frame, PreviewMargin);
        canvas.Children.Add(frame);

        PreviewHost.Child = canvas;
        return (canvas, image);
    }

    private static void AddVeil(Canvas canvas, Brush brush, Rect bounds)
    {
        var veil = new Border
        {
            Width = bounds.Width,
            Height = bounds.Height,
            Background = brush,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(veil, bounds.X);
        Canvas.SetTop(veil, bounds.Y);
        canvas.Children.Add(veil);
    }

    private void Restore(CoverCrop? initial)
    {
        if (initial is { } crop && crop.IsValid)
        {
            (_scale, _offsetX, _offsetY) = _viewport.FromCrop(crop);
            return;
        }

        _scale = _viewport.MinScale;
        double centeredX = (_viewport.FrameWidth - _viewport.PhotoWidth * _scale) / 2;
        double centeredY = (_viewport.FrameHeight - _viewport.PhotoHeight * _scale) / 2;
        (_offsetX, _offsetY) = _viewport.ClampOffset(centeredX, centeredY, _scale);
    }

    private void ApplyState()
    {
        double width = _viewport.PhotoWidth * _scale;
        double height = _viewport.PhotoHeight * _scale;
        _photoImage.Width = width;
        _photoImage.Height = height;
        Canvas.SetLeft(_photoImage, PreviewMargin + _offsetX);
        Canvas.SetTop(_photoImage, PreviewMargin + _offsetY);

        double relative = _scale / _viewport.MinScale;
        if (Math.Abs(ZoomSlider.Value - relative) > 1e-6)
        {
            _suppressZoom = true;
            ZoomSlider.Value = Math.Clamp(relative, ZoomSlider.Minimum, ZoomSlider.Maximum);
            _suppressZoom = false;
        }
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_ready)
            return;

        Point pointer = e.GetPosition(_canvas);
        ZoomAt(pointer.X - PreviewMargin, pointer.Y - PreviewMargin,
            Math.Pow(WheelZoomStep, e.Delta / WheelDeltaUnit));
        e.Handled = true;
    }

    private void ZoomAt(double anchorX, double anchorY, double factor)
    {
        double target = _viewport.ClampScale(_scale * factor);
        if (Math.Abs(target - _scale) < 1e-9)
            return;

        double photoX = (anchorX - _offsetX) / _scale;
        double photoY = (anchorY - _offsetY) / _scale;
        _scale = target;
        (_offsetX, _offsetY) = _viewport.ClampOffset(
            anchorX - photoX * _scale, anchorY - photoY * _scale, _scale);
        ApplyState();
    }

    private void OnZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready || _suppressZoom)
            return;

        double target = _viewport.ClampScale(_viewport.MinScale * e.NewValue);
        if (Math.Abs(target - _scale) < 1e-9)
            return;

        ZoomAt(_frameWidth / 2, _frameHeight / 2, target / _scale);
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        _dragging = true;
        _dragOrigin = e.GetPosition(_canvas);
        PreviewHost.CaptureMouse();
        e.Handled = true;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point pointer = e.GetPosition(_canvas);
        double deltaX = pointer.X - _dragOrigin.X;
        double deltaY = pointer.Y - _dragOrigin.Y;
        _dragOrigin = pointer;

        (_offsetX, _offsetY) = _viewport.ClampOffset(_offsetX + deltaX, _offsetY + deltaY, _scale);
        ApplyState();
        e.Handled = true;
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        PreviewHost.ReleaseMouseCapture();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        Crop = _viewport.ToCrop(_offsetX, _offsetY, _scale);
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Save();
            e.Handled = true;
        }
    }
}
