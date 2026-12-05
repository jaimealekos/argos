using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.Core.Model;

namespace Argos.App.Browser;

/// <summary>
/// Lienzo de la vista previa grande (docs/DISENO.md §8.2.5): pinta el mosaico, avisa al
/// ViewModel del tamaño disponible para recolocar las celdas y dibuja caras manuales sobre la
/// foto única (tarea 91).
/// </summary>
public partial class PreviewPane : UserControl
{
    private PreviewPanelViewModel? _viewModel;
    private bool _selecting;
    private Point _selectStart;
    private Rect _selectImage;
    private PreviewTile? _selectTile;

    /// <summary>Crea el lienzo de vista previa.</summary>
    public PreviewPane()
    {
        InitializeComponent();
        Mosaic.SizeChanged += (_, _) =>
        {
            ReportCanvasSize();
            if (_viewModel?.IsFaceLabelOpen == true)
                UpdateFaceEditor(focus: false);
        };
        Mosaic.MouseMove += OnMosaicMouseMove;
        Mosaic.LostMouseCapture += (_, _) =>
        {
            // Captura perdida a mitad del arrastre (cambio de ventana, diálogo): se descarta el rectángulo.
            if (!_selecting)
                return;
            CancelSelection();
            HideFaceEditor();
        };
        Mosaic.MouseLeftButtonUp += OnMosaicMouseUp;
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        Mosaic.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnMosaicMouseDown), handledEventsToo: true);
    }

    /// <summary>Doble clic sobre una celda: abrir el visor en esa foto.</summary>
    public event EventHandler<long>? TileActivated;

    /// <summary>Lienzo donde se colocan las celdas; lo usan las pruebas visuales.</summary>
    internal ItemsControl MosaicControl => Mosaic;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as PreviewPanelViewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        HideFaceEditor();
        ReportCanvasSize();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PreviewPanelViewModel.IsFaceLabelOpen)
            or nameof(PreviewPanelViewModel.FaceDraftRect))
        {
            if (_viewModel?.IsFaceLabelOpen == true)
                UpdateFaceEditor(focus: true);
            else
                HideFaceEditor();
        }
        else if (e.PropertyName == nameof(PreviewPanelViewModel.Tiles))
        {
            CancelSelection();
            HideFaceEditor();
        }
    }

    private void ReportCanvasSize()
    {
        if (DataContext is PreviewPanelViewModel viewModel)
            viewModel.SetCanvasSize(Math.Max(0, Mosaic.ActualWidth), Math.Max(0, Mosaic.ActualHeight));
    }

    private void OnMosaicMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        PreviewPanelViewModel? viewModel = _viewModel;
        if (viewModel?.IsFaceLabelOpen == true)
        {
            // Este clic es el que cierra la caja: quita el foco del campo (que guarda o descarta)
            // y no empieza otro rectángulo (tarea 96). Si el foco ya la cerró, la segunda llamada
            // es inocua: no hay caja abierta o el guardado en curso la deja en false.
            Focus();
            _ = viewModel.CommitOrCancelOnFocusLostAsync();
            e.Handled = true;
            return;
        }

        Focus();

        if (e.ClickCount >= 2)
        {
            PreviewTile? activated = FindTile(e.OriginalSource as DependencyObject);
            if (activated is null)
                return;

            TileActivated?.Invoke(this, activated.PhotoId);
            e.Handled = true;
            return;
        }

        if (viewModel is null || !viewModel.CanDrawManualFace || viewModel.Tiles.Count != 1)
            return;

        PreviewTile? tile = FindTile(e.OriginalSource as DependencyObject);
        if (tile is null || tile.PhotoId != viewModel.Tiles[0].PhotoId)
            return;

        Rect image = AbsoluteImageRect(tile);
        Point point = e.GetPosition(Mosaic);
        if (image.Width <= 0 || image.Height <= 0 || !image.Contains(point))
            return;

        _selecting = true;
        _selectStart = point;
        _selectImage = image;
        _selectTile = tile;
        SetDraft(new Rect(point, point));
        Mosaic.CaptureMouse();
        e.Handled = true;
    }

    private void OnMosaicMouseMove(object sender, MouseEventArgs e)
    {
        if (!_selecting)
            return;

        SetDraft(RectFrom(_selectStart, ClampToImage(e.GetPosition(Mosaic))));
    }

    private void OnMosaicMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_selecting)
            return;

        _selecting = false;
        Mosaic.ReleaseMouseCapture();
        Point end = ClampToImage(e.GetPosition(Mosaic));
        Rect rectangle = RectFrom(_selectStart, end);
        PreviewTile? tile = _selectTile;
        _selectTile = null;

        bool started = tile is not null && _viewModel is not null && _selectImage.Width > 0 && _selectImage.Height > 0
            && _viewModel.BeginManualFace(tile.PhotoId, new NormRect(
                (rectangle.X - _selectImage.X) / _selectImage.Width,
                (rectangle.Y - _selectImage.Y) / _selectImage.Height,
                rectangle.Width / _selectImage.Width,
                rectangle.Height / _selectImage.Height));

        if (!started)
            HideFaceEditor();

        e.Handled = true;
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _selecting)
        {
            CancelSelection();
            HideFaceEditor();
            Focus();
            e.Handled = true;
            return;
        }

        if (_viewModel is not { IsFaceLabelOpen: true } viewModel)
            return;

        if (e.Key == Key.Escape)
        {
            viewModel.CancelFaceLabel();
            HideFaceEditor();
            Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (await viewModel.AcceptFaceNameAsync())
                Focus();
        }
    }

    /// <summary>
    /// La caja de nombre pierde el foco por un clic fuera: vacía se descarta y con texto se
    /// guarda, sin aceptar la sugerencia pendiente (tarea 96).
    /// </summary>
    private async void OnFaceNameLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_viewModel is not { IsFaceLabelOpen: true } viewModel)
            return;

        // Sin foco nuevo (desactivar la ventana, un diálogo modal) no es un clic fuera.
        // El foco que se queda dentro de la caja (la sugerencia) tampoco.
        if (e.NewFocus is not DependencyObject target || IsInsideFaceEditor(target))
            return;

        await viewModel.CommitOrCancelOnFocusLostAsync();
    }

    /// <summary>Clic en la sugerencia: la lleva al campo como el primer Intro.</summary>
    private void OnFaceSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null || !_viewModel.AcceptFaceNameSuggestion())
            return;

        e.Handled = true;
    }

    private bool IsInsideFaceEditor(DependencyObject? source)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, FaceEditor))
                return true;

            source = source switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                FrameworkContentElement content => content.Parent,
                _ => LogicalTreeHelper.GetParent(source),
            };
        }

        return false;
    }

    /// <summary>Coloca el rectángulo y la caja del nombre a partir del estado del ViewModel.</summary>
    private void UpdateFaceEditor(bool focus)
    {
        if (_viewModel is null || _viewModel.FaceDraftRect is not NormRect rect)
        {
            HideFaceEditor();
            return;
        }

        PreviewTile? tile = _viewModel.Tiles.FirstOrDefault(item => item.PhotoId == _viewModel.FaceDraftPhotoId);
        if (tile is null)
        {
            HideFaceEditor();
            return;
        }

        Rect image = AbsoluteImageRect(tile);
        var pixel = new Rect(
            image.X + rect.X * image.Width,
            image.Y + rect.Y * image.Height,
            rect.W * image.Width,
            rect.H * image.Height);
        SetDraft(pixel);
        PlaceFaceEditor(pixel);
        FaceEditor.Visibility = Visibility.Visible;

        if (focus)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                FaceNameBox.Focus();
                FaceNameBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void PlaceFaceEditor(Rect rectangle)
    {
        FaceEditor.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = FaceEditor.DesiredSize.Width;
        double height = FaceEditor.DesiredSize.Height;
        double left = rectangle.Right + 8;
        double top = rectangle.Bottom + 8;

        if (left + width > Mosaic.ActualWidth)
            left = rectangle.Left - width - 8;
        if (top + height > Mosaic.ActualHeight)
            top = rectangle.Top - height - 8;

        Canvas.SetLeft(FaceEditor, Math.Clamp(left, 0, Math.Max(0, Mosaic.ActualWidth - width)));
        Canvas.SetTop(FaceEditor, Math.Clamp(top, 0, Math.Max(0, Mosaic.ActualHeight - height)));
    }

    private void SetDraft(Rect rectangle)
    {
        Canvas.SetLeft(FaceDraft, rectangle.X);
        Canvas.SetTop(FaceDraft, rectangle.Y);
        FaceDraft.Width = rectangle.Width;
        FaceDraft.Height = rectangle.Height;
        FaceDraft.Visibility = Visibility.Visible;
    }

    private void HideFaceEditor()
    {
        FaceDraft.Visibility = Visibility.Collapsed;
        FaceEditor.Visibility = Visibility.Collapsed;
    }

    private void CancelSelection()
    {
        if (!_selecting)
            return;

        _selecting = false;
        _selectTile = null;
        Mosaic.ReleaseMouseCapture();
    }

    private Point ClampToImage(Point point) => new(
        Math.Clamp(point.X, _selectImage.Left, _selectImage.Right),
        Math.Clamp(point.Y, _selectImage.Top, _selectImage.Bottom));

    private static Rect RectFrom(Point start, Point end) => new(
        Math.Min(start.X, end.X),
        Math.Min(start.Y, end.Y),
        Math.Abs(end.X - start.X),
        Math.Abs(end.Y - start.Y));

    /// <summary>Rectángulo real de la imagen de la celda, en coordenadas del lienzo del mosaico.</summary>
    private static Rect AbsoluteImageRect(PreviewTile tile) => new(
        tile.X + tile.ImageX,
        tile.Y + tile.ImageY,
        tile.ImageWidth,
        tile.ImageHeight);

    private static PreviewTile? FindTile(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: PreviewTile tile })
                return tile;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : null;
        }

        return null;
    }
}
