using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Common;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Queries;

namespace Argos.App.Browser;

/// <summary>
/// Control común de la pantalla Principal y la Línea temporal: columna izquierda + divisor + rejilla con cabecera y filtros +
/// divisor + vista previa con cabecera. La columna izquierda la rellena cada pestaña con
/// <see cref="LeftPane"/>; el panel «Datos de la foto» al pie es del control.
/// </summary>
public partial class PhotoWorkspace : UserControl
{
    private VirtualPhotoGrid? _panel;
    private bool _panelHooked;
    private Point _dragStart;
    private bool _dragging;
    private bool _dragStartedOnSpine;
    private PhotoCell? _pressedCell;
    private bool _narrow;
    private bool _leftOverlayOpen;

    /// <summary>Ancho por debajo del cual la columna izquierda se superpone (lo puede fijar la pestaña).</summary>
    public double NarrowWidth { get; set; } = 980;

    /// <summary>Ancho de la columna izquierda superpuesta (lo puede fijar la pestaña).</summary>
    public double NarrowPaneWidth { get; set; } = 300;

    /// <summary>Crea el control.</summary>
    public PhotoWorkspace()
    {
        InitializeComponent();
        Loaded += OnWorkspaceLoaded;
        SizeChanged += OnWorkspaceSizeChanged;
        PhotoItems.LayoutUpdated += (_, _) => HookPanel();
    }

    private PhotoWorkspaceViewModel? _workspace;

    /// <summary>Máquina compartida de rejilla, filtros, datos y vista previa; la fija la pestaña.</summary>
    public PhotoWorkspaceViewModel? Workspace
    {
        get => _workspace;
        set
        {
            _workspace = value;
            BindAudio(value);
        }
    }

    /// <summary>
    /// El botón, el divisor y el reproductor de notas se enlazan al espacio de trabajo y no al
    /// DataContext de la pestaña, que solo en Carpetas reenviaba el audio.
    /// </summary>
    private void BindAudio(PhotoWorkspaceViewModel? workspace)
    {
        AudioBadge.DataContext = workspace;
        AudioSplitter.DataContext = workspace;
        PreviewAudio.DataContext = workspace?.Audio;
        PreviewMonitor.DataContext = workspace?.Services.Interview;
        PreviewMonitor.Loader = workspace?.Services.Thumbs;
    }

    /// <summary>Contenido propio de la pestaña en la columna izquierda (árbol o lista de años).</summary>
    public object? LeftPane
    {
        get => GetValue(LeftPaneProperty);
        set => SetValue(LeftPaneProperty, value);
    }

    /// <summary>Propiedad de <see cref="LeftPane"/>.</summary>
    public static readonly DependencyProperty LeftPaneProperty =
        DependencyProperty.Register(nameof(LeftPane), typeof(object), typeof(PhotoWorkspace),
            new PropertyMetadata(null));

    /// <summary>Lee el ancho guardado de la columna izquierda; lo fija la pestaña.</summary>
    public Func<double>? LoadLeftWidth { get; set; }

    /// <summary>Guarda el ancho de la columna izquierda al soltar el divisor; lo fija la pestaña.</summary>
    public Action<double>? SaveLeftWidth { get; set; }

    /// <summary>Vuelve al ancho normal al hacer doble clic en el divisor; lo fija la pestaña.</summary>
    public Action? ResetLeftWidth { get; set; }

    /// <summary>Ancho mínimo de la columna izquierda.</summary>
    public double LeftMinWidth { get; set; } = 220;

    /// <summary>Ancho máximo de la columna izquierda.</summary>
    public double LeftMaxWidth { get; set; } = 420;

    /// <summary>Ancho por omisión de la columna izquierda.</summary>
    public double LeftDefaultWidth { get; set; } = 288;

    /// <summary>
    /// La columna izquierda se superpone al estrechar; el Mapa lo desactiva porque un mapa de 300 px
    /// superpuesto no sirve.
    /// </summary>
    public bool LeftCollapsible { get; set; } = true;

    /// <summary>
    /// Proporción del ancho para la columna cuando no hay ancho guardado (0 = usar
    /// <see cref="LeftDefaultWidth"/>). El Mapa pide 0,6, o 0,5 con la vista previa abierta.
    /// </summary>
    public double LeftAutoRatio { get; set; }

    /// <summary>Texto del botón de la columna izquierda en ventana estrecha.</summary>
    public string LeftPaneName { get; set; } = "Mostrar las carpetas";

    private bool _wired;
    private double _previewGridHeight;

    private void OnWorkspaceLoaded(object sender, RoutedEventArgs e)
    {
        if (Workspace is null)
            return;

        if (!_wired)
        {
            _wired = true;
            Workspace.Info.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(InfoPanelViewModel.IsDataOpen))
                    ApplyDataVisibility();
            };
            Workspace.Preview.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(PreviewPanelViewModel.IsOpen))
                    ApplyPreviewLayout();
                else if (args.PropertyName == nameof(PreviewPanelViewModel.HeaderDate))
                    UpdateHeaderDateVisibility();
            };
            Workspace.Grid.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(PhotoGridViewModel.Cells))
                    OnCellsChanged();
            };
            Workspace.Services.Interview.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(InterviewController.IsRecording))
                    UpdateAudioMaxHeight();
            };
            FilterControl.SizeChanged += (_, _) => ApplyHeaderCompaction(ActualWidth);
        }

        // Con poco ancho, el cambio de tamaño ya la ha plegado antes de cargar.
        if (!_narrow)
        {
            LeftColumn.MinWidth = LeftMinWidth;
            LeftColumn.MaxWidth = LeftMaxWidth;
            LeftColumn.Width = new GridLength(ApplyLeftMax(InitialLeftWidth()));
        }

        BrandSlot.SizeChanged -= OnBrandSizeChanged;
        BrandSlot.SizeChanged += OnBrandSizeChanged;
        LeftMenuButton.ToolTip = LeftPaneName;
        System.Windows.Automation.AutomationProperties.SetName(LeftMenuButton, LeftPaneName);
        Workspace.Preview.PixelsPerDip = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // Las caras sin nombre solo se filtran en modo organizar.
        Workspace.Filter.ShowUnnamedFacesFilter = Workspace.Services.Settings.OrganizeMode;
        ApplyPreviewLayout();
        ApplyDataVisibility();
        ApplyNarrowLayout(ActualWidth);
        ApplyHeaderCompaction(ActualWidth);
        UpdateHeaderDateVisibility();
        HookPanel();
    }

    /// <summary>
    /// Ancho de partida de la columna: el guardado si lo hay; si no, la proporción pedida por la
    /// pestaña o el ancho por omisión.
    /// </summary>
    private double InitialLeftWidth()
    {
        double saved = LoadLeftWidth?.Invoke() ?? 0;
        if (saved > 0)
            return saved;

        return LeftAutoRatio > 0 && ActualWidth > 0
            ? Math.Round(ActualWidth * LeftAutoRatio)
            : LeftDefaultWidth;
    }

    /// <summary>Recorta el ancho pintado al máximo que deja sitio a la rejilla y la vista previa.</summary>
    private double ApplyLeftMax(double width)
    {
        double min = EffectiveLeftMin();
        double available = ActualWidth <= 0
            ? LeftMaxWidth
            : ActualWidth - Resource("Argos.Width.Splitter", 8)
                - Resource("Argos.Width.GridMin", 360) - Resource("Argos.Width.Splitter", 8)
                - Resource("Argos.Width.PreviewMin", 320);
        double max = Math.Min(LeftMaxWidth, Math.Max(min, available));
        return Math.Clamp(width, min, max);
    }

    /// <summary>Mínimo de la columna: 264 con «Datos de la foto» abierto, si no el de la pestaña.</summary>
    private double EffectiveLeftMin() =>
        Workspace?.Info.IsDataOpen == true ? Resource("Argos.Width.FoldersWithData", 264) : LeftMinWidth;

    /// <summary>
    /// Reparte el ancho entre la rejilla y la vista previa: automático (ambas a partes iguales) o
    /// el ancho guardado para la vista previa.
    /// </summary>
    private void ApplyPreviewLayout()
    {
        if (Workspace is null)
            return;

        bool open = Workspace.PreviewOpen;
        PreviewHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PreviewSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (!open)
        {
            PreviewColumn.MinWidth = 0;
            PreviewColumn.Width = new GridLength(0);
            GridColumn.Width = new GridLength(1, GridUnitType.Star);
            return;
        }

        PreviewColumn.MinWidth = Resource("Argos.Width.PreviewMin", 320);
        double saved = Workspace.PreviewWidth;
        double shared = SharedWidth();
        if (saved > 0 && shared <= 0)
        {
            // Aún sin medir: ancho fijo provisional; el primer cambio de tamaño lo pasa a proporción.
            PreviewColumn.Width = new GridLength(saved);
            GridColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        else if (saved > 0)
        {
            // Proporción, no píxeles: al estrechar la ventana encogen a la vez la rejilla y la vista
            // previa, sin dejar bandas fijas a los lados de la foto.
            double grid = Math.Max(Resource("Argos.Width.GridMin", 360), shared - saved);
            PreviewColumn.Width = new GridLength(saved, GridUnitType.Star);
            GridColumn.Width = new GridLength(grid, GridUnitType.Star);
        }
        else
        {
            PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
            GridColumn.Width = new GridLength(1, GridUnitType.Star);
        }
    }

    /// <summary>Ancho que se reparten la rejilla y la vista previa (0 si aún no hay medida).</summary>
    private double SharedWidth()
    {
        if (ActualWidth <= 0)
            return 0;
        double left = LeftColumn.Width.IsAbsolute ? LeftColumn.Width.Value : LeftColumn.ActualWidth;
        return Math.Max(0, ActualWidth - left - 2 * Resource("Argos.Width.Splitter", 8));
    }

    /// <summary>Hueco sobre el contenido izquierdo donde la ventana principal aloja el letrero.</summary>
    internal ContentControl BrandHost => BrandSlot;

    /// <summary>Muestra u oculta el panel «Datos de la foto» al pie de la columna izquierda.</summary>
    private void ApplyDataVisibility()
    {
        if (Workspace is null)
            return;

        bool open = Workspace.Info.IsDataOpen;
        DataSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DataScroller.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DataSplitterRow.Height = open ? new GridLength(Resource("Argos.Width.Splitter", 8)) : new GridLength(0);
        LeftContentRow.MinHeight = open ? Resource("Argos.Height.TreeMin", 160) + BrandSlot.ActualHeight : 0;
        DataRow.MinHeight = open ? InfoPanelViewModel.MinDataHeight : 0;
        DataRow.Height = open
            ? Workspace.Info.DataHeight > 0 ? new GridLength(Workspace.Info.DataHeight) : new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        LeftColumn.MinWidth = _narrow ? 0 : EffectiveLeftMin();
        LeftColumn.MaxWidth = LeftMaxWidth;
    }

    private void OnBrandSizeChanged(object sender, SizeChangedEventArgs e) => ApplyDataVisibility();

    /// <summary>Valor de un recurso de `Metrics.xaml`, o el de reserva si aún no está cargado.</summary>
    private double Resource(string key, double fallback) => TryFindResource(key) is double value ? value : fallback;

    /// <summary>Máximo que puede ocupar la vista previa dejando la rejilla en su mínimo.</summary>
    private double MaxPreviewWidth()
    {
        double available = ActualWidth - LeftColumn.ActualWidth
            - Resource("Argos.Width.GridMin", 360) - Resource("Argos.Width.Splitter", 8);
        return Math.Max(Resource("Argos.Width.PreviewMin", 320), available);
    }

    /// <summary>Selecciona una foto y la trae a la vista; lo usa la pestaña al restaurar el historial.</summary>
    internal void SelectPhoto(long photoId)
    {
        if (Workspace is null)
            return;

        foreach (PhotoCell cell in Workspace.Grid.Cells)
        {
            if (cell.PhotoId != photoId)
                continue;

            Workspace.Grid.SelectSingle(cell);
            int index = Workspace.Grid.IndexOfItem(cell);
            if (index >= 0)
                _panel?.ScrollToIndex(index);
            return;
        }
    }

    /// <summary>
    /// La primera vez que se entra, el ItemsPresenter puede haber dejado el panel virtualizante
    /// visible sin engancharlo como anfitrión de los elementos (mide 0 y no vuelve a medirse).
    /// </summary>
    private void ForcePanelRealize()
    {
        if (_panel is not null && VisualTreeHelper.GetChildrenCount(_panel) > 0)
            return;

        ItemsPanelTemplate? template = PhotoItems.ItemsPanel;
        if (template is null)
            return;

        _panelHooked = false;
        _panel = null;
        PhotoItems.ItemsPanel = null;
        PhotoItems.ItemsPanel = template;
        PhotoItems.UpdateLayout();
        HookPanel();
    }

    private void HookPanel()
    {
        if (_panelHooked)
            return;

        _panel = FindVisualChild<VirtualPhotoGrid>(PhotoItems);
        if (_panel is null)
            return;

        _panelHooked = true;
        _panel.VisibleRangeReporter = OnVisibleRange;
    }

    private void OnVisibleRange(int first, int last)
    {
        if (Workspace is null)
            return;

        IReadOnlyList<GridItem> items = Workspace.Grid.Items;
        if (items.Count == 0)
            return;

        int from = Math.Max(0, first);
        int to = Math.Min(items.Count - 1, last);
        if (to < from)
            return;

        var ids = new List<long>(to - from + 1);
        for (int index = from; index <= to; index++)
        {
            if (items[index] is PhotoCell cell)
                ids.Add(cell.PhotoId);
        }

        _ = Workspace.Grid.LoadAttributesAsync(ids);
    }

    // ------------------------------------------------------------------ Rejilla y ventana

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            ApplyNarrowLayout(e.NewSize.Width);
            ApplyHeaderCompaction(e.NewSize.Width);

            // Ancho proporcional automático (Mapa): al cambiar el tamaño no se guarda nada, solo
            // se repinta la proporción.
            if (!_narrow && LeftAutoRatio > 0 && (LoadLeftWidth?.Invoke() ?? 0) <= 0)
                LeftColumn.Width = new GridLength(ApplyLeftMax(InitialLeftWidth()));

            // Ancho guardado puesto en píxeles antes de la primera medida: se pasa a proporción.
            if (PreviewColumn.Width.IsAbsolute && Workspace?.PreviewOpen == true && Workspace.PreviewWidth > 0)
                ApplyPreviewLayout();
        }
    }

    /// <summary>
    /// Compacta la cabecera al estrechar: «Ordenar:»
    /// completo ≥ 560, sin «Ordenar:» entre 400 y 559, y solo el icono con el deslizador a 96 por
    /// debajo de 400. Nunca se oculta el título ni el tamaño.
    /// </summary>
    private void ApplyHeaderCompaction(double windowWidth)
    {
        // W es el ancho útil de la fila de filtros (columna de la rejilla − 48); H le resta los
        // botones fijos visibles de la cabecera.
        double w = FilterControl.ActualWidth > 0
            ? FilterControl.ActualWidth
            : GridColumn.ActualWidth > 0
                ? GridColumn.ActualWidth - 48
                : Math.Max(0, windowWidth - LeftColumn.ActualWidth - Resource("Argos.Width.Splitter", 8)
                    - Resource("Argos.Width.Splitter", 8) - PreviewColumn.ActualWidth);
        double fixedButtons = 0;
        if (LeftMenuButton.Visibility == Visibility.Visible)
            fixedButtons += Resource("Argos.Height.IconButton", 44) + 8;
        if (Workspace?.Preview.IsOpen == false)
            fixedButtons += Resource("Argos.Height.IconButton", 44) + 8;
        double h = Math.Max(0, w - fixedButtons);

        bool full = h >= Resource("Argos.Filter.HeaderFullMin", 760);
        bool compact = !full && h >= Resource("Argos.Filter.HeaderCompactMin", 640);

        SortFull.Visibility = (full || compact) ? Visibility.Visible : Visibility.Collapsed;
        SortPrefix.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        SortIcon.Visibility = full || compact ? Visibility.Collapsed : Visibility.Visible;
        SizeSlider.Visibility = h >= Resource("Argos.Filter.HeaderSliderMin", 340) ? Visibility.Visible : Visibility.Collapsed;
        SizeSlider.Width = full || compact ? 120 : Resource("Argos.Filter.SliderCompact", 96);

        if (full || compact)
        {
            SortButton.Style = (Style)FindResource("Argos.Button.Subtle");
            SortButton.Width = double.NaN;
            SortButton.Height = 36;
            SortButton.Padding = new Thickness(12, 0, 12, 0);
            SortButton.ToolTip = "Ordenar";
        }
        else
        {
            SortButton.Style = (Style)FindResource("Argos.Button.Icon");
            SortButton.Width = 32;
            SortButton.Height = 32;
            SortButton.Padding = new Thickness(0);
            SortButton.ToolTip = $"Ordenar: {Workspace?.Grid.SortText}";
        }
    }

    private void OnLeftSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        double width = ApplyLeftMax(LeftColumn.ActualWidth);
        LeftColumn.Width = new GridLength(width);
        SaveLeftWidth?.Invoke(width);
    }

    private void OnLeftSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResetLeftWidth is null && SaveLeftWidth is null)
            return;

        if (ResetLeftWidth is not null)
            ResetLeftWidth();
        else
            SaveLeftWidth!(LeftDefaultWidth);

        LeftColumn.Width = new GridLength(ApplyLeftMax(InitialLeftWidth()));
        e.Handled = true;
    }

    private void OnPreviewSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        Workspace?.SavePreviewWidth(PreviewColumn.ActualWidth, MaxPreviewWidth());
        ApplyPreviewLayout();
    }

    private void OnPreviewSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        Workspace?.SetPreviewAuto();
        ApplyPreviewLayout();
        e.Handled = true;
    }

    private void OnDataSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        Workspace?.Info.SaveDataHeight(DataRow.ActualHeight);
        ApplyDataVisibility();
    }

    // ------------------------------------------------------------------ Filtros

    private void OnRemoveChipClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null && sender is Button { Tag: string key })
            Workspace.Filter.RemoveChip(key);
    }

    private void OnClearFiltersClick(object sender, RoutedEventArgs e) => Workspace?.Filter.ClearAll();

    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        if (SortButton.ContextMenu is not { } menu)
            return;

        if (Workspace is not null)
            UpdateSortChecks(menu, Workspace.Grid.Sort);
        ButtonMenu.Open(menu, SortButton);
    }

    private void OnSortNameAscClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.FolderThenName);

    private void OnSortNameDescClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.FolderThenNameDesc);

    private void OnSortDateAscClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.DateAsc);

    private void OnSortDateDescClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.DateDesc);

    private void OnSortRatingDescClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.RatingDesc);

    private void OnSortRatingAscClick(object sender, RoutedEventArgs e) => SetSort(PhotoSort.RatingAsc);

    private void SetSort(PhotoSort sort)
    {
        if (Workspace is not null)
        {
            Workspace.Grid.Sort = sort;
            if (SortButton.ContextMenu is { } menu)
                UpdateSortChecks(menu, sort);
        }
    }

    /// <summary>Marca la opción del menú que corresponde al orden activo.</summary>
    private static void UpdateSortChecks(ContextMenu menu, PhotoSort sort)
    {
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
            item.IsChecked = Enum.TryParse(item.Tag as string, out PhotoSort itemSort) && itemSort == sort;
    }

    private void OnPeopleModeAllClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null)
            Workspace.Filter.PeopleMode = PeopleMode.All;
    }

    private void OnPeopleModeAnyClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null)
            Workspace.Filter.PeopleMode = PeopleMode.Any;
    }

    private void OnAnalyzeContentClick(object sender, RoutedEventArgs e) =>
        Workspace?.AnalyzeContentCommand.Execute(null);

    // ------------------------------------------------------------------ Vista previa y datos

    private void OnTogglePreviewClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null)
            Workspace.PreviewOpen = !Workspace.PreviewOpen;
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeaderDateVisibility();

    /// <summary>Pinta la fecha en la cabecera solo cuando hay fecha y el espacio alcanza el mínimo.</summary>
    private void UpdateHeaderDateVisibility()
    {
        if (HeaderDateGroup is null || HeaderContainer is null || Workspace is null)
            return;

        double textWidth = HeaderContainer.ActualWidth - (HeaderButtons?.ActualWidth ?? 0);
        bool wide = textWidth >= Resource("Argos.Preview.HeaderDateMinWidth", 240);
        bool hasDate = !string.IsNullOrEmpty(Workspace.Preview.HeaderDate);
        HeaderDateGroup.Visibility = wide && hasDate ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFichaFullScreenClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null && Workspace.Grid.OpenViewerCommand.CanExecute(null))
            Workspace.Grid.OpenViewerCommand.Execute(null);
    }

    /// <summary>
    /// Doble clic en una celda de la vista previa: abre el visor en esa foto con la selección como
    /// secuencia, sin cambiarla.
    /// </summary>
    private void OnPreviewTileActivated(object? sender, long photoId)
    {
        if (Workspace is null)
            return;

        (IReadOnlyList<long> sequence, int index) = Workspace.Grid.ViewerSequence(photoId);
        if (sequence.Count == 0)
            return;

        Argos.App.Viewer.ViewerModule.Open(Workspace.Services, sequence, index);
    }

    private void OnFichaRatingChanged(object? sender, int rating) => Workspace?.Info.SetRating(rating);

    private void OnFichaPickChanged(object? sender, Pick pick) => Workspace?.Info.SetPick(pick);

    private void OnFichaColorChanged(object? sender, ColorLabel color) => Workspace?.Info.SetColor(color);

    /// <summary>Abre el visor sobre la selección en modo de añadir cara.</summary>
    private void OnAddPersonClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is null)
            return;

        IReadOnlyList<long> ids = Workspace.Grid.EffectiveIds();
        if (ids.Count == 0)
            return;

        int index = Math.Max(0, Workspace.Grid.IndexOf(Workspace.Grid.Current));
        Argos.App.Viewer.ViewerModule.Open(Workspace.Services, ids, index, addFace: true);
    }

    private void OnNoteLostFocus(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null && sender is TextBox box)
            Workspace.Info.SetNote(box.Text);
    }

    private void OnPlaceEditClick(object sender, RoutedEventArgs e) => Workspace?.Info.RequestPlace();

    private void OnOpenNegativeRollClick(object sender, RoutedEventArgs e)
    {
        if (Workspace?.Info.NegativeInfo is { } negative)
            Workspace.Services.Negatives?.OpenRoll(negative.RollId);
    }

    private void OnHeaderRollClick(object sender, RoutedEventArgs e) =>
        (DataContext as BrowserViewModel)?.OpenHeaderRoll();

    private void OnPlayRecordingClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null && sender is Button { DataContext: RecordingRow row })
            Workspace.Info.PlayRecordingCommand.Execute(row);
    }

    // ------------------------------------------------------------------ Menú contextual de la rejilla

    /// <summary>
    /// Menú de acciones de la foto: las de la sesión (entrevista, exportar, duplicados) y las
    /// de la rejilla (abrir, parecidas, girar, portada, editor, Explorador).
    /// </summary>
    private ContextMenu BuildGridActionsMenu()
    {
        if (Workspace is null)
            return new ContextMenu();

        AppServices services = Workspace.Services;
        PhotoGridViewModel grid = Workspace.Grid;
        var menu = new ContextMenu();

        var interview = new MenuItem { Header = "Entrevista" };
        interview.Click += OnGridInterviewClick;
        menu.Items.Add(interview);

        var export = new MenuItem { Header = "Exportar…" };
        export.Click += OnGridExportClick;
        menu.Items.Add(export);

        var metadata = new MenuItem { Header = "Editar metadatos…", InputGestureText = "Ctrl+M" };
        metadata.Click += OnGridMetadataClick;
        menu.Items.Add(metadata);

        var duplicates = new MenuItem { Header = "Buscar duplicados…" };
        duplicates.Click += OnGridDuplicatesClick;
        menu.Items.Add(duplicates);

        menu.Items.Add(new Separator());

        menu.Items.Add(new MenuItem
        {
            Header = "Abrir",
            Command = grid.OpenViewerCommand,
            InputGestureText = "Intro",
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Más como esta",
            Command = grid.MoreLikeThisCommand,
        });

        menu.Items.Add(new Separator());

        menu.Items.Add(new MenuItem
        {
            Header = "Girar a la izquierda",
            Command = grid.RotateLeftCommand,
            InputGestureText = "Ctrl+[",
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Girar a la derecha",
            Command = grid.RotateRightCommand,
            InputGestureText = "Ctrl+]",
        });

        menu.Items.Add(new Separator());

        var setCover = new MenuItem { Header = "Usar como portada de la carpeta", Command = grid.SetAsCoverCommand };
        var resetCover = new MenuItem { Header = "Quitar portada", Command = grid.ResetCoverCommand };
        var rollCover = new MenuItem { Header = "Usar como portada del carrete" };
        rollCover.Click += OnUseAsRollCoverClick;
        menu.Items.Add(setCover);
        menu.Items.Add(resetCover);
        menu.Items.Add(rollCover);

        menu.Items.Add(new Separator());

        menu.Items.Add(new MenuItem
        {
            Header = "Abrir con el editor",
            Command = grid.OpenInEditorCommand,
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Mostrar en el Explorador",
            Command = grid.ShowInExplorerCommand,
        });

        menu.Opened += (_, _) =>
        {
            bool cover = grid.Current?.IsCover == true;
            setCover.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
            resetCover.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
            interview.Visibility = services.Settings.OrganizeMode ? Visibility.Visible : Visibility.Collapsed;
            metadata.Visibility = services.Session is { ReadOnly: false } && grid.EffectiveIds().Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            rollCover.Visibility = services.Negatives is not null && grid.Current is { PhotoId: > 0 } current &&
                                   services.Negatives.RollForPhoto(current.PhotoId) is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
        };

        return menu;
    }

    private void OnUseAsRollCoverClick(object sender, RoutedEventArgs e)
    {
        if (Workspace?.Services.Negatives is not { } negatives ||
            Workspace.Grid.Current is not { PhotoId: > 0 } current)
        {
            return;
        }

        RollLink? roll = negatives.RollForPhoto(current.PhotoId);
        if (roll?.FolderRelPath is null)
            return;

        try
        {
            Workspace.Services.TryWithDatabase(session =>
            {
                Folder? folder = session.Db.Catalog.GetFolder(roll.FolderRelPath);
                if (folder is null)
                    throw new InvalidOperationException(
                        $"No se encuentra la carpeta {roll.FolderRelPath} del carrete {roll.Code} en el catálogo.");
                session.Db.Catalog.SetFolderCover(folder.Id, current.PhotoId);
            });
            BackgroundTask.Run(negatives.RefreshAsync(), Workspace.Services,
                "No se pudieron actualizar los carretes", "El enlace de los carretes no se ha actualizado");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Workspace.Services.Dialogs.ShowError("No se pudo usar la foto como portada del carrete", ex.Message);
        }
    }

    private void OnInfoMoreClick(object sender, RoutedEventArgs e)
    {
        if (PreviewMoreButton.ContextMenu is { } menu)
            ButtonMenu.Open(menu, PreviewMoreButton);
    }

    private async void OnGridInterviewClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null)
            await Workspace.Services.Interview.ToggleAsync();
    }

    private void OnGridExportClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is null)
            return;

        IReadOnlyList<long> ids = Workspace.Grid.EffectiveIds();
        if (ids.Count == 0)
            return;

        string title = Workspace.Services.Session is { } session ? Path.GetFileName(session.RootPath) : "Colección";
        MemoryModule.OpenExport(Workspace.Services, ids, title);
    }

    private void OnGridDuplicatesClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is not null)
            MemoryModule.OpenDuplicates(Workspace.Services);
    }

    /// <summary>«Editar metadatos…»: solo con selección y con la colección escribible.</summary>
    private void OnGridMetadataClick(object sender, RoutedEventArgs e)
    {
        if (CanEditMetadata())
            OpenMetadataDialog();
    }

    private bool CanEditMetadata() =>
        Workspace?.Services.Session is { ReadOnly: false } && Workspace.Grid.EffectiveIds().Count > 0;

    private void OpenMetadataDialog()
    {
        if (Workspace is null)
            return;

        IReadOnlyList<long> ids = Workspace.Grid.EffectiveIds();
        if (ids.Count == 0)
            return;

        var viewModel = new EditMetadataViewModel(Workspace.Services, ids);
        var dialog = new EditMetadataDialog(viewModel) { Owner = Window.GetWindow(this) };
        dialog.ShowDialog();
    }

    // ------------------------------------------------------------------ Rejilla: ratón

    private void OnPhotoRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Workspace is null)
            return;

        PhotoCell? cell = FindCell(e.OriginalSource as DependencyObject);
        if (cell is null)
            return;

        if (cell.IsSelected)
            Workspace.Grid.Current = cell;
        else
            Workspace.Grid.SelectSingle(cell);
    }

    private void OnPhotoMouseDown(object sender, MouseButtonEventArgs e)
    {
        // El ScrollViewer de la plantilla marca MouseDown como Handled al burbujear; se usa el
        // evento tunelante y se filtra el botón izquierdo.
        if (Workspace is null || e.ChangedButton != MouseButton.Left || IsWithinScrollBar(e.OriginalSource as DependencyObject))
            return;

        PhotoItems.Focus();
        PhotoCell? cell = FindCell(e.OriginalSource as DependencyObject);
        if (cell is not null)
        {
            cell.IsPressed = true;
            _pressedCell = cell;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                Workspace.Grid.ExtendSelection(cell);
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                Workspace.Grid.ToggleSelection(cell);
            else
                Workspace.Grid.SelectSingle(cell);

            if (e.ClickCount == 2)
                Workspace.Grid.OpenViewerCommand.Execute(null);
            return;
        }

        _dragStart = e.GetPosition(PhotoItems);
        _dragStartedOnSpine = IsOnSpine(e.OriginalSource as DependencyObject);
        _dragging = true;
        Mouse.Capture(PhotoItems);
        SelectionRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRect, _dragStart.X);
        Canvas.SetTop(SelectionRect, _dragStart.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
    }

    private void ClearPressed()
    {
        if (_pressedCell is null)
            return;

        _pressedCell.IsPressed = false;
        _pressedCell = null;
    }

    private void OnPhotoMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;

        Point point = e.GetPosition(PhotoItems);
        double left = Math.Min(point.X, _dragStart.X);
        double top = Math.Min(point.Y, _dragStart.Y);
        Canvas.SetLeft(SelectionRect, left);
        Canvas.SetTop(SelectionRect, top);
        SelectionRect.Width = Math.Abs(point.X - _dragStart.X);
        SelectionRect.Height = Math.Abs(point.Y - _dragStart.Y);
    }

    private void OnPhotoMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        ClearPressed();
        if (!_dragging)
            return;

        _dragging = false;
        Mouse.Capture(null);
        SelectionRect.Visibility = Visibility.Collapsed;
        Rect rectangle = new(Canvas.GetLeft(SelectionRect), Canvas.GetTop(SelectionRect),
            SelectionRect.Width, SelectionRect.Height);

        if (IsPlainClick(rectangle))
        {
            if (ShouldClearSelection(rectangle, _dragStartedOnSpine))
                Workspace?.Grid.ClearSelection();
            return;
        }

        SelectInRectangle(rectangle);
    }

    private void SelectInRectangle(Rect rectangle)
    {
        if (Workspace is null)
            return;

        var selected = new List<PhotoCell>();
        IReadOnlyList<GridItem> items = Workspace.Grid.Items;
        for (int index = 0; index < items.Count; index++)
        {
            if (items[index] is not PhotoCell cell)
                continue;

            if (PhotoItems.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
                continue;

            GeneralTransform transform = container.TransformToAncestor(PhotoItems);
            Rect bounds = transform.TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
            if (rectangle.IntersectsWith(bounds))
                selected.Add(cell);
        }

        Workspace.Grid.SelectMany(selected);
    }

    // ------------------------------------------------------------------ Rejilla: teclado y rueda

    private void OnPhotoWheel(object sender, MouseWheelEventArgs e)
    {
        if (Workspace is null || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        double step = 32;
        double next = Workspace.Grid.CellSize + (e.Delta > 0 ? step : -step);
        Workspace.Grid.CellSize = Math.Clamp(next, PhotoGridViewModel.MinCellSize, PhotoGridViewModel.MaxCellSize);
        e.Handled = true;
    }

    private void OnAudioBadgeClick(object sender, RoutedEventArgs e)
    {
        if (Workspace is null || sender is not FrameworkElement { Tag: long photoId })
            return;

        PhotoCell? cell = Workspace.Grid.Cells.FirstOrDefault(item => item.PhotoId == photoId);
        if (cell is null)
            return;

        Workspace.Grid.SelectSingle(cell);
        if (!Workspace.PreviewOpen)
            Workspace.PreviewOpen = true;
        if (!Workspace.IsAudioOpen)
            Workspace.ToggleAudio();
    }

    private void OnAudioToggleClick(object sender, RoutedEventArgs e) => Workspace?.ToggleAudio();

    /// <summary>
    /// Parte del alto de la vista previa que puede ocupar el reproductor de notas, también al mover
    /// el divisor a mano: con muchas notas la foto no desaparece y la lista se desplaza.
    /// </summary>
    private const double AudioMaxShare = 0.5;
    private const double InterviewMonitorMargin = 6;

    private void OnPreviewGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _previewGridHeight = e.NewSize.Height;
        UpdateAudioMaxHeight();
    }

    /// <summary>
    /// Tope del reproductor: el monitor de la entrevista se lleva su alto, así que el tope se
    /// recalcula al cambiar el tamaño y también al empezar o parar la grabación.
    /// </summary>
    private void UpdateAudioMaxHeight()
    {
        double monitor = Workspace?.Services.Interview.IsRecording == true
            ? Resource("Argos.Height.InterviewMonitor", 124) + InterviewMonitorMargin
            : 0;
        double max = Math.Max(0, _previewGridHeight - monitor) * AudioMaxShare;
        // La fila frena el divisor; el reproductor mide con ese tope y su lista saca barra.
        AudioRow.MaxHeight = max;
        PreviewAudio.MaxHeight = max;
        UpdateAudioMinHeight();
    }

    /// <summary>
    /// El divisor no deja el reproductor por debajo de onda, controles y primera nota.
    /// Oculto no reserva nada.
    /// </summary>
    private void UpdateAudioMinHeight() =>
        AudioRow.MinHeight = PreviewAudio.IsVisible ? Math.Max(0, Math.Min(PreviewAudio.CompactHeight, AudioRow.MaxHeight)) : 0;

    private void OnPreviewAudioLayoutChanged(object sender, SizeChangedEventArgs e) => UpdateAudioMinHeight();

    /// <summary>Cada vez que se abre, el reproductor vuelve a su alto natural (con el tope del 50 %).</summary>
    private void OnPreviewAudioVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        PhotoRow.Height = new GridLength(1, GridUnitType.Star);
        AudioRow.Height = GridLength.Auto;
        UpdateAudioMinHeight();
    }

    /// <summary>
    /// El divisor deja las dos filas en píxeles: la foto vuelve a ser proporcional para seguir al
    /// tamaño de la ventana y el reproductor se queda con el alto que eligió el usuario.
    /// </summary>
    private void OnAudioSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        double chosen = AudioRow.ActualHeight;
        PhotoRow.Height = new GridLength(1, GridUnitType.Star);
        AudioRow.Height = new GridLength(chosen);
    }

    private void OnPhotoKeyDown(object sender, KeyEventArgs e)
    {
        if (Workspace is null)
            return;

        PhotoGridViewModel grid = Workspace.Grid;
        int columns = Math.Max(1, _panel?.VisibleColumns ?? 1);
        int rows = Math.Max(1, _panel?.VisibleRows ?? 1);

        switch (e.Key)
        {
            case Key.Left:
                grid.MoveCurrent(-1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.Right:
                grid.MoveCurrent(1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.Up:
                MoveVertical(grid, -1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.Down:
                MoveVertical(grid, 1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.Home:
                grid.MoveCurrentTo(0, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.End:
                grid.MoveCurrentTo(grid.Cells.Count - 1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.PageUp:
                grid.MoveCurrent(-columns * rows, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.PageDown:
                grid.MoveCurrent(columns * rows, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                break;
            case Key.Space:
                if (grid.Current is { } current)
                    grid.ToggleSelection(current);
                break;
            case Key.A when (Keyboard.Modifiers & ModifierKeys.Control) != 0:
                grid.SelectAll();
                break;
            case Key.Escape:
                grid.ClearSelection();
                break;
            case Key.Enter:
                if (grid.OpenViewerCommand.CanExecute(null))
                    grid.OpenViewerCommand.Execute(null);
                break;
            default:
                e.Handled = HandleTagShortcut(e);
                return;
        }

        if (grid.Current is { } focused)
            _panel?.ScrollToIndex(grid.IndexOfItem(focused));

        e.Handled = true;
    }

    /// <summary>
    /// Flechas ↑ ↓: la foto de la fila vecina cuyo centro queda más cerca en horizontal; en su
    /// defecto, un salto por fotos.
    /// </summary>
    private void MoveVertical(PhotoGridViewModel grid, int direction, bool extend)
    {
        if (_panel is { } panel && grid.Current is { } current)
        {
            int itemIndex = grid.IndexOfItem(current);
            int target = panel.RowNeighbor(itemIndex, direction);
            if (target != itemIndex && target >= 0 && target < grid.Items.Count
                && grid.Items[target] is PhotoCell cell)
            {
                if (extend)
                    grid.ExtendSelection(cell);
                else
                    grid.SelectSingle(cell);
                return;
            }
        }

        grid.MoveCurrent(direction * Math.Max(1, _panel?.VisibleColumns ?? 1), extend);
    }

    private bool HandleTagShortcut(KeyEventArgs e)
    {
        if (Workspace is null)
            return false;

        if (!TaggingShortcuts.TryResolve(e.Key, Keyboard.Modifiers, out TagShortcut shortcut))
            return false;

        PhotoGridViewModel grid = Workspace.Grid;
        if (shortcut.Rating is int stars)
            return grid.SetRatingOnSelection(stars);
        if (shortcut.Pick is Pick pick)
            return grid.SetPickOnSelection(pick);
        if (shortcut.Color is ColorLabel color)
            return grid.SetColorOnSelection(color);
        return false;
    }

    private void OnWorkspaceKeyDown(object sender, KeyEventArgs e)
    {
        if (Workspace is null || e.OriginalSource is TextBox)
            return;

        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (control && e.Key == Key.OemOpenBrackets)
        {
            if (Workspace.Grid.RotateLeftCommand.CanExecute(null))
                Workspace.Grid.RotateLeftCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (control && e.Key == Key.OemCloseBrackets)
        {
            if (Workspace.Grid.RotateRightCommand.CanExecute(null))
                Workspace.Grid.RotateRightCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (control && e.Key == Key.M)
        {
            if (CanEditMetadata())
            {
                OpenMetadataDialog();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.P)
        {
            Workspace.PreviewOpen = !Workspace.PreviewOpen;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None)
        {
            Workspace.ToggleAudio();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None
            && Workspace.PreviewOpen && !Workspace.Preview.IsEmpty)
        {
            Workspace.Preview.ToggleFacesCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.I or Key.F9)
        {
            Workspace.Info.IsDataOpen = !Workspace.Info.IsDataOpen;
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ Ventana estrecha

    private void ApplyNarrowLayout(double width)
    {
        if (Workspace is null)
            return;

        bool narrow = LeftCollapsible && width > 0 && width < NarrowWidth;
        if (narrow == _narrow)
            return;

        _narrow = narrow;
        LeftMenuButton.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;

        if (narrow)
        {
            LeftColumn.Width = new GridLength(0);
            LeftColumn.MinWidth = 0;
            Grid.SetColumnSpan(LeftPanel, 1);
            Grid.SetColumn(LeftPanel, 2);
            LeftPanel.HorizontalAlignment = HorizontalAlignment.Left;
            LeftPanel.Width = NarrowPaneWidth;
            Panel.SetZIndex(LeftPanel, 30);
            SetLeftOverlay(false);
        }
        else
        {
            SetLeftOverlay(false);
            LeftPanel.ClearValue(WidthProperty);
            LeftPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(LeftPanel, 0);
            Panel.SetZIndex(LeftPanel, 0);
            LeftColumn.MinWidth = EffectiveLeftMin();
            LeftColumn.MaxWidth = LeftMaxWidth;
            LeftColumn.Width = new GridLength(ApplyLeftMax(InitialLeftWidth()));
        }

        ApplyPreviewLayout();
    }

    private void OnLeftMenuClick(object sender, RoutedEventArgs e) => SetLeftOverlay(!_leftOverlayOpen);

    /// <summary>Cierra la columna izquierda superpuesta; lo usa la pestaña al elegir en el árbol.</summary>
    internal void CloseLeftOverlay() => SetLeftOverlay(false);

    /// <summary>Pasa el foco a la rejilla (Intro o Tab desde la columna de años).</summary>
    internal void FocusGrid() => PhotoItems.Focus();

    private void OnLeftScrimClick(object sender, MouseButtonEventArgs e) => SetLeftOverlay(false);

    private void SetLeftOverlay(bool open)
    {
        _leftOverlayOpen = open && _narrow;
        LeftScrim.Visibility = _leftOverlayOpen ? Visibility.Visible : Visibility.Collapsed;
        LeftPanel.Visibility = !_narrow || _leftOverlayOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ Apoyo

    /// <summary>Indica si el origen del clic cae dentro de una barra de desplazamiento.</summary>
    private static bool IsWithinScrollBar(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ScrollBar)
                return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : null;
        }

        return false;
    }

    /// <summary>Lado en píxeles por debajo del cual un arrastre cuenta como un simple clic.</summary>
    private const double MinimumDragSize = 4;

    /// <summary>Rectángulo de arrastre demasiado pequeño para ser una selección: es un clic.</summary>
    internal static bool IsPlainClick(Rect rectangle) =>
        rectangle.Width < MinimumDragSize || rectangle.Height < MinimumDragSize;

    /// <summary>
    /// Un clic sin arrastre limpia la selección salvo que empezara sobre un lomo de año, que no
    /// cambia la selección ni la vista previa.
    /// </summary>
    internal static bool ShouldClearSelection(Rect rectangle, bool startedOnSpine) =>
        IsPlainClick(rectangle) && !startedOnSpine;

    /// <summary>Indica si el elemento pulsado está dentro de un lomo de año o de mes.</summary>
    internal static bool IsOnSpine(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement element &&
                (element.DataContext is YearSpineCell || element.DataContext is MonthSpineCell))
                return true;
            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private static PhotoCell? FindCell(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: PhotoCell cell })
                return cell;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                return match;
            T? found = FindVisualChild<T>(child);
            if (found is not null)
                return found;
        }

        return null;
    }

    /// <summary>Fila de filtros del espacio de trabajo; la usan las pruebas visuales.</summary>
    internal FilterBar FilterControlHost => FilterControl;

    /// <summary>Fija el ancho de la columna de la rejilla; lo usan las pruebas visuales.</summary>
    internal void SetGridWidthForTests(double width) => GridColumn.Width = new GridLength(width);

    /// <summary>
    /// Fija el menú contextual de la rejilla, de «Más acciones» y del clic derecho en la vista
    /// previa; lo llama la pestaña.
    /// </summary>
    internal void AttachGridActionsMenu()
    {
        ContextMenu menu = BuildGridActionsMenu();
        PhotoItems.ContextMenu = menu;
        PreviewMoreButton.ContextMenu = menu;
        PreviewControl.ContextMenu = menu;
    }

    /// <summary>Vuelve a pintar el ancho guardado de la columna izquierda.</summary>
    internal void RefreshLeftWidth() =>
        LeftColumn.Width = new GridLength(ApplyLeftMax(InitialLeftWidth()));

    /// <summary>Reengancha el panel virtualizante tras cambiar las celdas; lo llama la pestaña.</summary>
    internal void OnCellsChanged()
    {
        PhotoItems.InvalidateMeasure();
        _panel?.InvalidateMeasure();
        Dispatcher.BeginInvoke(new Action(ForcePanelRealize), System.Windows.Threading.DispatcherPriority.Loaded);

        // Tras un reordenado por datos nuevos, la foto actual (o la primera visible) sigue a la
        // vista; se hace en la misma vuelta que la realización del panel.
        if (Workspace is { } workspace && workspace.Grid.TakeScrollAnchor() is long anchor)
            Dispatcher.BeginInvoke(new Action(() => ScrollToPhoto(anchor)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ScrollToPhoto(long photoId)
    {
        if (Workspace is null || _panel is null)
            return;

        PhotoCell? cell = Workspace.Grid.Cells.FirstOrDefault(item => item.PhotoId == photoId);
        int index = Workspace.Grid.IndexOfItem(cell);
        if (index >= 0)
            _panel.ScrollToIndex(index);
    }
}
