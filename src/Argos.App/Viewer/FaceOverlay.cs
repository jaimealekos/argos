using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Argos.Core.Model;

namespace Argos.App.Viewer;

/// <summary>Datos de una cara movida: identificador y rectángulo de pantalla nuevos.</summary>
public sealed class FaceMoveEventArgs : EventArgs
{
    /// <summary>Crea los datos del movimiento.</summary>
    public FaceMoveEventArgs(long faceId, NormRect rect)
    {
        FaceId = faceId;
        Rect = rect;
    }

    /// <summary>Cara movida.</summary>
    public long FaceId { get; }

    /// <summary>Rectángulo normalizado en coordenadas de pantalla.</summary>
    public NormRect Rect { get; }
}

/// <summary>
/// Dibuja los rectángulos de las caras sobre la imagen. Traduce el rectángulo normalizado de cada
/// cara a la caja que ocupa la imagen en pantalla y respeta los colores y estilos de DISENO.
/// </summary>
public sealed class FaceOverlay : Canvas
{
    private const double DragThreshold = 3;
    private const double HandleSize = 8;
    private const double MinFaceSize = 0.02;
    private const double HaloInset = 1;
    private const double SelectedThickness = 3;
    private const double NormalThickness = 2;
    private const double IgnoredThickness = 1;
    private const double LabelHeight = 28;
    private const double LabelPadding = 10;
    private const double LabelCornerRadius = 999;
    private const double LabelFontSize = 14;
    private const double LabelMaxWidth = 240;
    private const double LabelGap = 4;
    private const double LabelSpaceBelow = 36;

    private FaceBoxViewModel? _dragFace;
    private Point _dragStart;
    private NormRect _dragRect;
    private bool _dragged;
    private int _resizeHandle = -1;

    /// <summary>Caras que se dibujan.</summary>
    public static readonly DependencyProperty FacesProperty = DependencyProperty.Register(
        nameof(Faces), typeof(IEnumerable), typeof(FaceOverlay), new PropertyMetadata(null, OnFacesChanged));

    /// <summary>Rectángulo que ocupa la imagen dentro del lienzo.</summary>
    public static readonly DependencyProperty ImageRectProperty = DependencyProperty.Register(
        nameof(ImageRect), typeof(Rect), typeof(FaceOverlay), new PropertyMetadata(Rect.Empty, OnVisualChanged));

    /// <summary>Mostrar u ocultar las caras.</summary>
    public static readonly DependencyProperty ShowFacesProperty = DependencyProperty.Register(
        nameof(ShowFaces), typeof(bool), typeof(FaceOverlay), new PropertyMetadata(false, OnVisualChanged));

    /// <summary>Cara seleccionada.</summary>
    public static readonly DependencyProperty SelectedFaceProperty = DependencyProperty.Register(
        nameof(SelectedFace), typeof(FaceBoxViewModel), typeof(FaceOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnVisualChanged));

    /// <summary>Se puede editar (organizar y colección escribible).</summary>
    public static readonly DependencyProperty CanEditProperty = DependencyProperty.Register(
        nameof(CanEdit), typeof(bool), typeof(FaceOverlay), new PropertyMetadata(false, OnVisualChanged));

    private static readonly DependencyPropertyDescriptor SelectedFaceDescriptor =
        DependencyPropertyDescriptor.FromProperty(SelectedFaceProperty, typeof(FaceOverlay));

    /// <summary>Crea la capa de caras.</summary>
    public FaceOverlay() =>
        SelectedFaceDescriptor.AddValueChanged(this, (_, _) => SelectedFaceChanged?.Invoke(this, EventArgs.Empty));

    /// <summary>Cambió la cara seleccionada.</summary>
    public event EventHandler? SelectedFaceChanged;

    /// <summary>Clic en una cara.</summary>
    public event EventHandler<FaceBoxViewModel>? FaceClicked;

    /// <summary>Doble clic en una cara (nombrar).</summary>
    public event EventHandler<FaceBoxViewModel>? FaceInvoked;

    /// <summary>Se ha terminado de arrastrar una cara a otro sitio.</summary>
    public event EventHandler<FaceMoveEventArgs>? FaceMoved;

    /// <summary>Caras que se dibujan.</summary>
    public IEnumerable? Faces
    {
        get => (IEnumerable?)GetValue(FacesProperty);
        set => SetValue(FacesProperty, value);
    }

    /// <summary>Rectángulo de la imagen en el lienzo.</summary>
    public Rect ImageRect
    {
        get => (Rect)GetValue(ImageRectProperty);
        set => SetValue(ImageRectProperty, value);
    }

    /// <summary>Mostrar las caras.</summary>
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

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragFace is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(this);
        Vector delta = current - _dragStart;
        if (!_dragged && delta.Length < DragThreshold)
            return;
        _dragged = true;

        double dx = ImageRect.Width > 0 ? delta.X / ImageRect.Width : 0;
        double dy = ImageRect.Height > 0 ? delta.Y / ImageRect.Height : 0;
        _dragRect = _resizeHandle >= 0
            ? ResizeRect(_dragRect, _resizeHandle, dx, dy)
            : new NormRect(_dragRect.X + dx, _dragRect.Y + dy, _dragRect.W, _dragRect.H).Clamp();
        Rebuild();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        FaceBoxViewModel? face = _dragFace;
        if (face is null)
            return;

        ReleaseMouseCapture();
        _dragFace = null;
        _resizeHandle = -1;
        e.Handled = true;

        if (_dragged)
        {
            _dragged = false;
            FaceMoved?.Invoke(this, new FaceMoveEventArgs(face.FaceId, _dragRect));
        }
    }

    private static void OnFacesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var overlay = (FaceOverlay)d;
        if (e.OldValue is INotifyCollectionChanged oldCollection)
            oldCollection.CollectionChanged -= overlay.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newCollection)
            newCollection.CollectionChanged += overlay.OnCollectionChanged;
        overlay.Rebuild();
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FaceOverlay)d).Rebuild();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        Children.Clear();
        if (!ShowFaces || Faces is null || ImageRect.Width <= 0 || ImageRect.Height <= 0)
            return;

        foreach (object? item in Faces)
        {
            if (item is FaceBoxViewModel face)
                AddFace(face);
        }
    }

    private void AddFace(FaceBoxViewModel face)
    {
        NormRect rect = _dragFace is not null && ReferenceEquals(_dragFace, face) ? _dragRect : face.Rect;
        double left = ImageRect.X + rect.X * ImageRect.Width;
        double top = ImageRect.Y + rect.Y * ImageRect.Height;
        double width = Math.Max(1, rect.W * ImageRect.Width);
        double height = Math.Max(1, rect.H * ImageRect.Height);

        bool selected = ReferenceEquals(face, SelectedFace);
        Brush stroke = ResolveBrush(selected ? "Argos.Brush.Face.Suggested" : StrokeKey(face), Colors.White);
        double thickness = selected ? SelectedThickness
            : face.State == FaceState.Ignored ? IgnoredThickness
            : NormalThickness;

        var halo = new Rectangle
        {
            Width = width + 2 * HaloInset,
            Height = height + 2 * HaloInset,
            Stroke = ResolveBrush("Argos.Brush.Face.Halo", Color.FromRgb(0x73, 0, 0)),
            StrokeThickness = HaloInset,
            IsHitTestVisible = false,
        };
        SetLeft(halo, left - HaloInset);
        SetTop(halo, top - HaloInset);
        Children.Add(halo);

        var box = new Rectangle
        {
            Width = width,
            Height = height,
            Stroke = stroke,
            StrokeThickness = thickness,
            Fill = Brushes.Transparent,
            Cursor = CanEdit ? Cursors.Hand : Cursors.Arrow,
            Tag = face,
        };
        if (face.State == FaceState.Ignored)
            box.StrokeDashArray = new DoubleCollection { 1, 2 };
        else if (face.State != FaceState.Confirmed)
            box.StrokeDashArray = new DoubleCollection { 4, 3 };
        box.MouseLeftButtonDown += OnBoxMouseDown;
        SetLeft(box, left);
        SetTop(box, top);
        Children.Add(box);

        if (selected && CanEdit)
            AddHandles(face, left, top, width, height);

        AddLabel(face, left, top, width, height);
    }

    private void AddLabel(FaceBoxViewModel face, double left, double top, double width, double height)
    {
        bool suggested = face.IsSuggested;
        Brush background = face.State == FaceState.Unconfirmed && !suggested
            ? ResolveBrush("Argos.Brush.Face.Unconfirmed", Color.FromRgb(0xFF, 0xC8, 0x3D))
            : ResolveBrush("Argos.Brush.Face.LabelBackground", Color.FromArgb(0xE6, 0x16, 0x16, 0x16));
        Brush foreground = face.State == FaceState.Unconfirmed && !suggested
            ? new SolidColorBrush(Color.FromRgb(0x1C, 0x1B, 0x19))
            : Brushes.White;

        var border = new Border
        {
            CornerRadius = new CornerRadius(LabelCornerRadius),
            Height = LabelHeight,
            Padding = new Thickness(LabelPadding, 0, LabelPadding, 0),
            Background = background,
            BorderBrush = ResolveBrush("Argos.Brush.Face.LabelBorder", Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = face.Label,
                FontSize = LabelFontSize,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = LabelMaxWidth,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = foreground,
            },
        };

        border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double labelWidth = border.DesiredSize.Width;
        double labelTop = top + height + LabelGap;
        if (ImageRect.Bottom - (top + height) < LabelSpaceBelow)
            labelTop = top - LabelHeight - LabelGap;

        SetLeft(border, left + (width - labelWidth) / 2);
        SetTop(border, Math.Max(0, labelTop));
        Children.Add(border);
    }

    private void AddHandles(FaceBoxViewModel face, double left, double top, double width, double height)
    {
        for (int handle = 0; handle < 8; handle++)
        {
            (double x, double y) = HandlePoint(handle, left, top, width, height);
            var grip = new Rectangle
            {
                Width = HandleSize,
                Height = HandleSize,
                Fill = Brushes.White,
                Stroke = ResolveBrush("Argos.Brush.Face.Halo", Color.FromRgb(0x73, 0, 0)),
                StrokeThickness = 1,
                Cursor = HandleCursor(handle),
                Tag = (face, handle),
            };
            grip.MouseLeftButtonDown += OnHandleMouseDown;
            SetLeft(grip, x - HandleSize / 2);
            SetTop(grip, y - HandleSize / 2);
            Children.Add(grip);
        }
    }

    private static (double X, double Y) HandlePoint(int handle, double left, double top, double width, double height) =>
        handle switch
        {
            0 => (left, top),
            1 => (left + width / 2, top),
            2 => (left + width, top),
            3 => (left + width, top + height / 2),
            4 => (left + width, top + height),
            5 => (left + width / 2, top + height),
            6 => (left, top + height),
            _ => (left, top + height / 2),
        };

    private static Cursor HandleCursor(int handle) => handle switch
    {
        0 or 4 => Cursors.SizeNWSE,
        2 or 6 => Cursors.SizeNESW,
        1 or 5 => Cursors.SizeNS,
        _ => Cursors.SizeWE,
    };

    private static NormRect ResizeRect(NormRect rect, int handle, double dx, double dy)
    {
        double left = rect.X;
        double top = rect.Y;
        double right = rect.X + rect.W;
        double bottom = rect.Y + rect.H;

        bool movesLeft = handle is 0 or 6 or 7;
        bool movesRight = handle is 2 or 3 or 4;
        bool movesTop = handle is 0 or 1 or 2;
        bool movesBottom = handle is 4 or 5 or 6;

        if (movesLeft)
            left += dx;
        if (movesRight)
            right += dx;
        if (movesTop)
            top += dy;
        if (movesBottom)
            bottom += dy;

        if (right - left < MinFaceSize)
        {
            if (movesLeft)
                left = right - MinFaceSize;
            else
                right = left + MinFaceSize;
        }

        if (bottom - top < MinFaceSize)
        {
            if (movesTop)
                top = bottom - MinFaceSize;
            else
                bottom = top + MinFaceSize;
        }

        return new NormRect(left, top, right - left, bottom - top).Clamp();
    }

    private void OnHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Rectangle { Tag: (FaceBoxViewModel face, int handle) } || !CanEdit)
            return;

        SelectedFace = face;
        _dragFace = face;
        _resizeHandle = handle;
        _dragRect = face.Rect;
        _dragStart = e.GetPosition(this);
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Rectangle { Tag: FaceBoxViewModel face })
            return;

        SelectedFace = face;
        FaceClicked?.Invoke(this, face);

        if (e.ClickCount >= 2)
        {
            FaceInvoked?.Invoke(this, face);
            e.Handled = true;
            return;
        }

        if (CanEdit)
        {
            _dragFace = face;
            _resizeHandle = -1;
            _dragRect = face.Rect;
            _dragStart = e.GetPosition(this);
            _dragged = false;
            CaptureMouse();
        }

        e.Handled = true;
    }

    private static string StrokeKey(FaceBoxViewModel face) => face switch
    {
        { State: FaceState.Confirmed } => "Argos.Brush.Face.Confirmed",
        { State: FaceState.Ignored } => "Argos.Brush.Face.Ignored",
        _ when face.IsSuggested => "Argos.Brush.Face.Suggested",
        _ => "Argos.Brush.Face.Unconfirmed",
    };

    private Brush ResolveBrush(string key, Color fallback) =>
        TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
