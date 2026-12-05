using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Argos.App.Shell;

namespace Argos.App.Viewer;

/// <summary>
/// Tira de miniaturas de la parte inferior del visor: virtualizada, con la foto actual centrada
/// y resaltada y un clic en cualquier miniatura que salta a ella.
/// </summary>
public partial class Filmstrip : UserControl
{
    // Celda de 88 más los 4 px de margen a cada lado.
    private const double ItemExtent = 96;

    // Distingue la selección que fija SyncSelection de la que hace el usuario en la lista.
    private bool _syncingSelection;

    /// <summary>Crea la tira.</summary>
    public Filmstrip()
    {
        InitializeComponent();
        ItemsHost.SelectionChanged += OnSelectionChanged;
    }

    /// <summary>Identificadores de las fotos de la tira.</summary>
    public static readonly DependencyProperty PhotoIdsProperty = DependencyProperty.Register(
        nameof(PhotoIds), typeof(IEnumerable), typeof(Filmstrip), new PropertyMetadata(null, OnChanged));

    /// <summary>Posición de la foto actual.</summary>
    public static readonly DependencyProperty CurrentIndexProperty = DependencyProperty.Register(
        nameof(CurrentIndex), typeof(int), typeof(Filmstrip), new PropertyMetadata(0, OnCurrentIndexChanged));

    /// <summary>Cargador de miniaturas.</summary>
    public static readonly DependencyProperty LoaderProperty = DependencyProperty.Register(
        nameof(Loader), typeof(ThumbnailLoader), typeof(Filmstrip), new PropertyMetadata(null, OnChanged));

    /// <summary>Se ha elegido una miniatura (por su índice).</summary>
    public event EventHandler<int>? PhotoActivated;

    /// <summary>Fotos de la tira.</summary>
    public IEnumerable? PhotoIds
    {
        get => (IEnumerable?)GetValue(PhotoIdsProperty);
        set => SetValue(PhotoIdsProperty, value);
    }

    /// <summary>Foto actual.</summary>
    public int CurrentIndex
    {
        get => (int)GetValue(CurrentIndexProperty);
        set => SetValue(CurrentIndexProperty, value);
    }

    /// <summary>Cargador de miniaturas.</summary>
    public ThumbnailLoader? Loader
    {
        get => (ThumbnailLoader?)GetValue(LoaderProperty);
        set => SetValue(LoaderProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Filmstrip)d).SyncSelection();

    private static void OnCurrentIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Filmstrip)d).SyncSelection();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int selected = ItemsHost.SelectedIndex;

        // Ctrl+clic sobre la miniatura actual la suelta (queda en -1): se vuelve a marcar.
        if (selected < 0)
        {
            SyncSelection();
            return;
        }

        // Tampoco es una elección del usuario la selección que el ListBox aplica al cargarse:
        // su enlace OneWay recibe el CurrentIndex por defecto (0) mientras la ventana todavía
        // no ha fijado la foto de inicio. Solo se avisa cuando la selección se separa de la
        // foto actual, que es lo que ocurre cuando el usuario pulsa otra miniatura.
        if (!_syncingSelection && selected != CurrentIndex)
            PhotoActivated?.Invoke(this, selected);

        CenterCurrent();
    }

    /// <summary>Alinea la selección de la lista con la foto actual y la centra.</summary>
    private void SyncSelection()
    {
        if (ItemsHost.SelectedIndex == CurrentIndex)
        {
            CenterCurrent();
            return;
        }

        _syncingSelection = true;
        try
        {
            // SetCurrentValue no sustituye el enlace OneWay de Filmstrip.xaml.
            ItemsHost.SetCurrentValue(ListBox.SelectedIndexProperty, CurrentIndex);
        }
        finally
        {
            _syncingSelection = false;
        }

        CenterCurrent();
    }

    /// <summary>Desplaza la tira para que la miniatura actual quede en el centro.</summary>
    private void CenterCurrent()
    {
        if (CurrentIndex < 0)
            return;

        double offset = CurrentIndex * ItemExtent - (ItemsHost.ActualWidth - ItemExtent) / 2;
        FindScrollViewer(ItemsHost)?.ScrollToHorizontalOffset(Math.Max(0, offset));
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
                return viewer;

            ScrollViewer? nested = FindScrollViewer(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }
}
