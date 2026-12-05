using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.Core.Faces;
using Argos.Core.Model;

namespace Argos.App.Faces;

/// <summary>
/// Pestaña Caras: lista de grupos a la izquierda, mesa de caras del grupo elegido en el centro y el
/// panel de análisis emergente. La barra de acciones se compacta midiendo lo que ocupa cada paso y
/// el teclado mueve un cursor visible (docs/diseno-grafico/tarea-64-caras.md §3.9 y §4).
/// </summary>
public partial class FacesView : UserControl, IScreenActivation
{
    private readonly AppServices _services;
    private readonly FaceBoardViewModel _board;
    private readonly AnalysisViewModel _analysis;
    private FaceGridPanel? _facePanel;
    private int _focusedIndex = -1;
    private bool _servicesHooked;
    private bool _populatingScope;
    private long _loadedVersion = -1;
    private double _lastBarWidth = -1;
    private string? _focusedGroupKey;
    private BarSet? _suggestionBar;
    private BarSet? _clusterBar;
    private BarSet? _looseBar;

    /// <summary>Crea la mesa sobre una colección abierta.</summary>
    public FacesView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();

        _board = new FaceBoardViewModel(services);
        _analysis = new AnalysisViewModel(services);
        NavigationWiring.Attach(_board, services.Navigation);
        DataContext = _board;

        AnalysisHost.Initialize(services, _analysis);
        AnalysisPopup.PlacementTarget = AnalyzeButton;

        BuildBarActions();
        _board.PropertyChanged += OnBoardPropertyChanged;
        FolderSelector.SelectionChanged += OnScopeChanged;
        FacesGrid.LayoutUpdated += (_, _) => LocateGridPanel();
        FacesGrid.PreviewMouseWheel += OnFacesGridPreviewMouseWheel;
        FacesGrid.GotKeyboardFocus += (_, _) => ApplyCursorToFaces();
        FacesGrid.LostKeyboardFocus += (_, _) => ClearCursorRing();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_servicesHooked)
        {
            _services.AnalysisFinished += OnAnalysisFinished;
            _servicesHooked = true;
        }

        // LayoutUpdated salta en cada pase de diseño de todo el despachador: solo mientras la
        // vista está cargada, para que una vista cerrada no siga viva ni trabajando.
        BarRow.LayoutUpdated -= OnBarRowLayoutUpdated;
        BarRow.LayoutUpdated += OnBarRowLayoutUpdated;
        _analysis.Attach();
        PopulateFolderSelector();
        LocateGridPanel();
        ApplyBarCompaction();
        await _board.ReloadAsync();
        _loadedVersion = _services.CatalogVersion;
        ApplyPendingNavigation();
    }

    /// <summary>
    /// Al volver a la pestaña: recarga la mesa si el catálogo cambió mientras estaba oculta y
    /// consume siempre la navegación pendiente (persona o panel de análisis).
    /// </summary>
    public void OnActivated()
    {
        bool changed = _services.CatalogVersion != _loadedVersion;
        if (changed || _services.Navigation.HasPendingFaces)
            _ = ReactivateAsync(changed);
    }

    private async Task ReactivateAsync(bool reload)
    {
        if (reload)
        {
            await _board.ReloadAsync();
            _loadedVersion = _services.CatalogVersion;
        }

        ApplyPendingNavigation();
    }

    private void ApplyPendingNavigation()
    {
        FacesNavigation? request = _services.Navigation.TakePendingFaces();
        if (request is null)
            return;

        if (request.PersonId is long personId)
            _board.SelectPerson(personId);

        if (request.OpenAnalysis)
        {
            _board.FolderScope = request.AnalysisScope;
            _analysis.FolderScope = request.AnalysisScope;
            AnalysisPopup.IsOpen = true;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_servicesHooked)
        {
            _services.AnalysisFinished -= OnAnalysisFinished;
            _servicesHooked = false;
        }

        BarRow.LayoutUpdated -= OnBarRowLayoutUpdated;
        _analysis.Detach();
    }

    private void OnBarRowLayoutUpdated(object? sender, EventArgs e) => RefreshBarIfWidthChanged();

    private async void OnAnalysisFinished(object? sender, EventArgs e)
    {
        // El análisis puede terminar en un hilo de fondo: la mesa se recarga en el de interfaz.
        if (_services.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => _board.ReloadAsync()).Task.Unwrap();
            return;
        }

        await _board.ReloadAsync();
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FaceBoardViewModel.SelectedGroup):
                string? key = _board.SelectedGroup?.Key;
                if (key != _focusedGroupKey)
                {
                    _focusedIndex = -1;
                    ClearCursorRing();
                }
                _focusedGroupKey = key;
                ApplyBarCompaction();
                break;
            case nameof(FaceBoardViewModel.Faces):
                ApplyCursorToFaces();
                break;
            case nameof(FaceBoardViewModel.CropSize):
                UpdateSizeTooltip();
                break;
            case nameof(FaceBoardViewModel.HasSelection):
            case nameof(FaceBoardViewModel.ScopeText):
            case nameof(FaceBoardViewModel.HeaderSelectionSuffix):
                UpdateBarTexts();
                break;
        }
    }

    private void OnAnalyzeClick(object sender, RoutedEventArgs e)
    {
        _analysis.FolderScope = _board.FolderScope;
        AnalysisPopup.IsOpen = true;
    }

    // ------------------------------------------------------------------ Tamaño de la columna izquierda

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool leftChanged = UpdateLeftColumnWidth(e.NewSize.Width);
        ApplyBarCompaction();
        if (leftChanged)
            Dispatcher.BeginInvoke(ApplyBarCompaction, DispatcherPriority.Loaded);
    }

    /// <summary>Ajusta la columna izquierda con el ancho de la ventana; devuelve si cambió.</summary>
    private bool UpdateLeftColumnWidth(double viewWidth)
    {
        Window? window = Window.GetWindow(this);
        double width = window is null
            ? viewWidth
            : double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
        double breakWidth = Resource("Argos.Faces.ColumnBreak", 1180);
        double wide = Resource("Argos.Faces.ColumnWide", 320);
        double narrow = Resource("Argos.Faces.ColumnNarrow", 264);
        double wanted = width >= breakWidth ? wide : narrow;
        if (Math.Abs(LeftColumn.Width.Value - wanted) <= 0.5)
            return false;

        LeftColumn.Width = new GridLength(wanted);
        return true;
    }

    // ------------------------------------------------------------------ Barra de acciones

    private void OnBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            RefreshBarIfWidthChanged();
    }

    private void RefreshBarIfWidthChanged()
    {
        if (UpdateLeftColumnWidth(ActualWidth))
        {
            Dispatcher.BeginInvoke(ApplyBarCompaction, DispatcherPriority.Loaded);
            return;
        }

        double width = BarRow.ActualWidth;
        if (width <= 0 || Math.Abs(width - _lastBarWidth) <= 0.5)
            return;
        ApplyBarCompaction();
    }

    private void BuildBarActions()
    {
        _suggestionBar = new BarSet(SuggestionActions, SuggestionMore, SuggestionCloseSep, SuggestionOtherSep,
            BoardGroupKind.Suggestion);
        _suggestionBar.Add(new BarAction(SuggestionConfirm, "Check", "Sí, es", "Intro", 1,
            primary: true, secondary: false, overflowable: false, tooltip: null, family: "close"));
        _suggestionBar.Add(new BarAction(SuggestionRemove, "Close", "Quitar del grupo", "Supr", 2,
            primary: false, secondary: true, overflowable: false, tooltip: null, family: "sculpt"));
        _suggestionBar.Add(new BarAction(SuggestionIgnore, "Ignore", "Ignorar", "I", 3,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
        _suggestionBar.Add(new BarAction(SuggestionSeparate, "Split", "Separar en un grupo nuevo", null, 4,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
        _suggestionBar.Add(new BarAction(SuggestionAssign, "Name", "Asignar a persona", "A", 5,
            primary: false, secondary: false, overflowable: true, tooltip: "Asignar", family: "other"));

        _clusterBar = new BarSet(ClusterActions, ClusterMore, ClusterCloseSep, null, BoardGroupKind.Cluster);
        _clusterBar.Add(new BarAction(ClusterAssign, "Name", "Asignar a persona", "Intro", 1,
            primary: true, secondary: false, overflowable: false, tooltip: "Asignar", family: "close"));
        _clusterBar.Add(new BarAction(ClusterRemove, "Close", "Quitar del grupo", "Supr", 2,
            primary: false, secondary: true, overflowable: false, tooltip: null, family: "sculpt"));
        _clusterBar.Add(new BarAction(ClusterIgnore, "Ignore", "Ignorar", "I", 3,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
        _clusterBar.Add(new BarAction(ClusterSeparate, "Split", "Separar en un grupo nuevo", null, 4,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
        _clusterBar.Add(new BarAction(ClusterMerge, "Merge", "Unir con grupo", null, 5,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));

        _looseBar = new BarSet(LooseActions, LooseMore, LooseCloseSep, null, BoardGroupKind.Loose);
        _looseBar.Add(new BarAction(LooseAssign, "Name", "Asignar a persona", "Intro", 1,
            primary: true, secondary: false, overflowable: false, tooltip: "Asignar", family: "close"));
        _looseBar.Add(new BarAction(LooseIgnore, "Ignore", "Ignorar", "I", 3,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
        _looseBar.Add(new BarAction(LooseMerge, "Merge", "Unir con grupo", null, 5,
            primary: false, secondary: false, overflowable: true, tooltip: null, family: "sculpt"));
    }

    /// <summary>
    /// Compacta la barra por pasos medidos (tarea 64 §4): teclas, tamaño plegado, desborde de una en
    /// una, secundarias en icono, principal corto y, al final, todo lo que no es el principal a «Más».
    /// </summary>
    private void ApplyBarCompaction()
    {
        BarSet? bar = CurrentBar();
        SuggestionActions.Visibility = _board.IsSuggestion ? Visibility.Visible : Visibility.Collapsed;
        ClusterActions.Visibility = _board.IsCluster ? Visibility.Visible : Visibility.Collapsed;
        LooseActions.Visibility = _board.IsLoose ? Visibility.Visible : Visibility.Collapsed;

        double width = BarRow.ActualWidth;
        if (width <= 0)
            return;
        _lastBarWidth = width;

        LegendText.Visibility = width >= Resource("Argos.Faces.LegendMin", 720)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (bar is null)
            return;

        ResetBar(bar);
        if (Fits(bar, width))
        {
            FinishBar(bar);
            return;
        }

        SetKeysVisible(bar, false);
        if (Fits(bar, width))
        {
            FinishBar(bar);
            return;
        }

        SetSizeFolded(true);
        if (Fits(bar, width))
        {
            FinishBar(bar);
            return;
        }

        foreach (BarAction action in bar.Actions
                     .Where(item => item.Overflowable)
                     .OrderByDescending(item => item.Priority))
        {
            action.Overflowed = true;
            UpdateVisibility(bar);
            if (Fits(bar, width))
            {
                FinishBar(bar);
                return;
            }
        }

        foreach (BarAction action in bar.Actions.Where(item => item.Secondary).Reverse())
        {
            SetIconOnly(action, true);
            if (Fits(bar, width))
            {
                FinishBar(bar);
                return;
            }
        }

        SetPrimaryShort(bar);
        if (Fits(bar, width))
        {
            FinishBar(bar);
            return;
        }

        foreach (BarAction action in bar.Actions.Where(item => !item.Primary))
            action.Overflowed = true;
        UpdateVisibility(bar);
        FinishBar(bar);
    }

    private bool Fits(BarSet bar, double width)
    {
        bar.Panel.InvalidateMeasure();
        SizeHost.InvalidateMeasure();
        bar.Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SizeHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double needed = bar.Panel.DesiredSize.Width + SizeHost.DesiredSize.Width + SizeHost.Margin.Left;
        return needed <= width + 0.5;
    }

    private void ResetBar(BarSet bar)
    {
        foreach (BarAction action in bar.Actions)
        {
            action.Overflowed = false;
            SetIconOnly(action, false);
            action.Button.Visibility = Visibility.Visible;
            if (action.Keycap is not null)
                action.Keycap.Visibility = Visibility.Visible;
        }

        if (bar.Primary.Name is not null)
            bar.Primary.Name.MaxWidth = Resource("Argos.Faces.NameMax", 160);
        SetPrimaryText(bar, shortText: false);
        bar.More.Visibility = bar.Kind == BoardGroupKind.Loose ? Visibility.Collapsed : Visibility.Visible;
        SetSizeFolded(false);
        UpdateSeparators(bar);
        bar.More.ContextMenu = BuildMenu(bar);
    }

    private void FinishBar(BarSet bar)
    {
        UpdateVisibility(bar);
        bar.More.ContextMenu = BuildMenu(bar);
        UpdateTooltips(bar);
    }

    private void UpdateTooltips(BarSet? bar)
    {
        if (bar is null)
            return;

        bool hasSelection = _board.HasSelection;
        foreach (BarAction action in bar.Actions)
        {
            string label = ReferenceEquals(action.Button, SuggestionConfirm) && _board.IsSuggestion
                ? _board.ConfirmText
                : action.Label;
            string name = action.Key is null ? label : $"{label} ({action.Key})";
            AutomationProperties.SetName(action.Button, name);
            AutomationProperties.SetHelpText(action.Button, $"Se aplica a {_board.ScopeText}.");
            ToolTipService.SetShowOnDisabled(action.Button, true);

            if (!hasSelection && action.Family == "sculpt")
                action.Button.ToolTip = "Elige primero las caras que no son de este grupo";
            else if (!hasSelection && action.Family == "close" && _board.IsLoose)
                action.Button.ToolTip = "Elige primero las caras de una misma persona";
            else
                action.Button.ToolTip = name;
        }
    }

    private void UpdateVisibility(BarSet bar)
    {
        foreach (BarAction action in bar.Actions)
        {
            if (!action.Overflowed)
                continue;
            action.Button.Visibility = Visibility.Collapsed;
        }

        bool anyOverflow = bar.Actions.Any(item => item.Overflowed);
        bar.More.Visibility = bar.Kind == BoardGroupKind.Loose
            ? anyOverflow ? Visibility.Visible : Visibility.Collapsed
            : Visibility.Visible;
        UpdateSeparators(bar);
    }

    private void UpdateSeparators(BarSet bar)
    {
        bool close = bar.Actions.Any(action => action.Button.Visibility == Visibility.Visible
            && action.Family == "close");
        bool sculpt = bar.Actions.Any(action => action.Button.Visibility == Visibility.Visible
            && action.Family == "sculpt");
        bool other = bar.Actions.Any(action => action.Button.Visibility == Visibility.Visible
            && action.Family == "other");

        if (bar.CloseSeparator is not null)
            bar.CloseSeparator.Visibility = close && (sculpt || other) ? Visibility.Visible : Visibility.Collapsed;
        if (bar.OtherSeparator is not null)
            bar.OtherSeparator.Visibility = sculpt && other ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetKeysVisible(BarSet bar, bool visible)
    {
        foreach (BarAction action in bar.Actions)
        {
            if (action.Keycap is not null)
                action.Keycap.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetIconOnly(BarAction action, bool iconOnly)
    {
        if (action.IconOnly == iconOnly)
            return;

        action.IconOnly = iconOnly;
        if (iconOnly)
        {
            action.FullContent ??= action.Button.Content;
            action.Button.Content = Glyph(action.Glyph);
            action.Button.Style = (Style)FindResource(action.Secondary
                ? "Argos.Button.Secondary.IconOnly"
                : "Argos.Button.Subtle.IconOnly");
            action.Button.Width = Resource("Argos.Faces.IconOnlyWidth", 44);
            action.Button.MinWidth = 0;
            action.Button.Padding = new Thickness(0);
        }
        else
        {
            if (action.FullContent is not null)
                action.Button.Content = action.FullContent;
            action.Button.Style = action.FullStyle;
            action.Button.ClearValue(WidthProperty);
            action.Button.ClearValue(MinWidthProperty);
            action.Button.ClearValue(PaddingProperty);
        }
    }

    private void SetPrimaryShort(BarSet bar)
    {
        if (bar.Primary.Name is not null)
            bar.Primary.Name.MaxWidth = Resource("Argos.Faces.NameMin", 48);
        SetPrimaryText(bar, shortText: true);
    }

    private void SetPrimaryText(BarSet bar, bool shortText)
    {
        BarAction primary = bar.Primary;
        if (primary.Name is null || string.IsNullOrEmpty(primary.ShortLabel))
            return;
        primary.Name.Text = shortText ? primary.ShortLabel : primary.Label;
    }

    private void SetSizeFolded(bool folded)
    {
        SizeFull.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        SizeButton.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        if (folded && SizePopup.IsOpen)
            SizePopup.IsOpen = false;
        UpdateSizeTooltip();
    }

    private ContextMenu BuildMenu(BarSet bar)
    {
        var menu = new ContextMenu();
        foreach (BarAction action in bar.Actions)
        {
            if (!action.Overflowed)
                continue;

            var item = new MenuItem
            {
                Header = action.Label,
                Command = action.Button.Command,
                InputGestureText = action.Key,
                Icon = new TextBlock
                {
                    Text = Glyph(action.Glyph),
                    FontFamily = (FontFamily)FindResource("Argos.Font.Icons"),
                    FontSize = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            menu.Items.Add(item);
        }

        if (bar.Kind != BoardGroupKind.Loose)
        {
            if (menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            var ignore = new MenuItem
            {
                Header = "Ignorar grupo",
                Command = _board.IgnoreGroupCommand,
                InputGestureText = "I",
                Icon = new TextBlock
                {
                    Text = Glyph("Ignore"),
                    FontFamily = (FontFamily)FindResource("Argos.Font.Icons"),
                    FontSize = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            menu.Items.Add(ignore);
        }

        return menu;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
            return;

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void UpdateBarTexts()
    {
        foreach (BarSet? bar in new[] { _suggestionBar, _clusterBar, _looseBar })
        {
            if (bar is null)
                continue;
            bar.More.ContextMenu = BuildMenu(bar);
        }

        UpdateTooltips(CurrentBar());
        UpdateSizeTooltip();
    }

    private void UpdateSizeTooltip()
    {
        string text = $"Tamaño del recorte: {_board.CropSize:0} px";
        SizeSlider.ToolTip = text;
        AutomationProperties.SetName(SizeSlider, text);
        SizeButton.ToolTip = text;
        AutomationProperties.SetName(SizeButton, text);
    }

    private void OnSizeButtonClick(object sender, RoutedEventArgs e)
    {
        SizePopup.PlacementTarget = SizeButton;
        SizePopup.Placement = PlacementMode.Bottom;
        SizePopup.HorizontalOffset = SizeButton.ActualWidth - Resource("Argos.Faces.SizeFlyoutWidth", 240);
        SizePopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => SizePopupSlider.Focus(), DispatcherPriority.Input);
    }

    private void OnSizePopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        SizePopup.IsOpen = false;
        SizeButton.Focus();
        e.Handled = true;
    }

    private void OnFacesGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        AdjustCropSize(e.Delta > 0 ? 8 : -8);
        e.Handled = true;
    }

    private void AdjustCropSize(double delta)
    {
        _board.CropSize = Math.Clamp(_board.CropSize + delta, 96, 200);
    }

    private BarSet? CurrentBar() => _board.IsSuggestion
        ? _suggestionBar
        : _board.IsCluster
            ? _clusterBar
            : _board.IsLoose
                ? _looseBar
                : null;

    // ------------------------------------------------------------------ Menú de la lista de grupos

    /// <summary>
    /// Clic derecho en una fila de sugerencias o de grupos sin nombre: menú con las acciones
    /// sobre el grupo entero (tarea 90). Caras sueltas no tiene menú: no es un grupo.
    /// </summary>
    private void OnGroupListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement((ItemsControl)sender, source) is not ListBoxItem
            {
                DataContext: BoardGroupItem group,
            } row)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        menu.Items.Add(GroupMenuItem("Name", "Asignar a persona…", group, _board.AssignPersonCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(GroupMenuItem("Close", "Quitar", group, _board.RemoveGroupCommand));
        menu.Items.Add(GroupMenuItem("Ignore", "Ignorar", group, _board.IgnoreGroupCommand));
        menu.IsOpen = true;
    }

    private MenuItem GroupMenuItem(string glyph, string label, BoardGroupItem group,
        IAsyncRelayCommand command)
    {
        var item = new MenuItem
        {
            Header = label,
            IsEnabled = _board.CanEdit,
            Icon = new TextBlock
            {
                Text = Glyph(glyph),
                FontFamily = (FontFamily)FindResource("Argos.Font.Icons"),
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        item.Click += (_, _) => BackgroundTask.Run(RunOnWholeGroupAsync(group, command), _services,
            "No puedo actuar sobre el grupo", $"No se ha podido completar «{label.TrimEnd('…')}»");
        return item;
    }

    private async Task RunOnWholeGroupAsync(BoardGroupItem group,
        IAsyncRelayCommand command)
    {
        await _board.FocusWholeGroupAsync(group).ConfigureAwait(true);
        if (command.CanExecute(null))
            await command.ExecuteAsync(null).ConfigureAwait(true);
    }

    private static string Glyph(string name) => name switch
    {
        "Check" => "\uE73E",
        "Close" => "\uE711",
        "Ignore" => "\uED1A",
        "Split" => "\uE8C6",
        "Name" => "\uE8EC",
        "AddPerson" => "\uE8FA",
        "Merge" => "\uE71B",
        _ => string.Empty,
    };

    // ------------------------------------------------------------------ Selector de carpeta

    private void PopulateFolderSelector()
    {
        _populatingScope = true;
        try
        {
            FolderSelector.Items.Clear();
            FolderSelector.Items.Add(new FolderChoice(null, "Toda la colección"));
            IReadOnlyList<Folder> folders = _services.TryWithDatabase(session => session.Db.Catalog.GetFolders())
                ?? Array.Empty<Folder>();
            foreach (Folder folder in folders)
                FolderSelector.Items.Add(new FolderChoice(folder.RelPath, folder.RelPath));

            FolderSelector.SelectedIndex = 0;
        }
        finally
        {
            _populatingScope = false;
        }
    }

    private void OnScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingScope)
            return;

        if (FolderSelector.SelectedItem is FolderChoice choice)
            _board.FolderScope = choice.RelPath;
    }

    // ------------------------------------------------------------------ Rejilla virtualizada

    private void LocateGridPanel()
    {
        if (_facePanel is not null)
            return;

        _facePanel = FindDescendant<FaceGridPanel>(FacesGrid);
        if (_facePanel is not null)
            _facePanel.VisibleRangeReporter = _board.RequestCrops;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            T? nested = FindDescendant<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    // ------------------------------------------------------------------ Ratón

    private void OnFaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BoardFaceItem item })
            return;

        // El foco va a la rejilla para que funcionen las flechas, Supr, N, Intro y Ctrl+Z.
        FacesGrid.Focus();

        if (e.ClickCount == 2)
        {
            _board.OpenPhotoCommand.Execute(item);
            e.Handled = true;
            return;
        }

        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (control)
        {
            item.IsSelected = !item.IsSelected;
        }
        else if (shift && _focusedIndex >= 0)
        {
            SelectRange(_focusedIndex, IndexOf(item));
        }
        else
        {
            ClearSelection();
            item.IsSelected = true;
        }

        _focusedIndex = IndexOf(item);
        ApplyCursorToFaces();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ Teclado

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox)
            return;
        if (!IsWithinGrid(e.OriginalSource))
            return;

        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        int columns = _facePanel?.VisibleColumns ?? 1;

        if (control && e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus)
        {
            AdjustCropSize(e.Key is Key.Add or Key.OemPlus ? 8 : -8);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                MoveFocus(-1, shift);
                break;
            case Key.Right:
                MoveFocus(1, shift);
                break;
            case Key.Up:
                MoveFocus(-columns, shift);
                break;
            case Key.Down:
                MoveFocus(columns, shift);
                break;
            case Key.Home:
                MoveFocusTo(0, shift);
                break;
            case Key.End:
                MoveFocusTo(_board.Faces.Count - 1, shift);
                break;
            case Key.PageUp:
                _board.MoveGroupSelection(-1);
                break;
            case Key.PageDown:
                _board.MoveGroupSelection(1);
                break;
            case Key.Space:
                OpenFocused();
                break;
            case Key.A when control:
                SelectAll();
                break;
            case Key.Z when control:
                _board.UndoCommand.Execute(null);
                break;
            case Key.Y when control:
                _board.RedoCommand.Execute(null);
                break;
            case Key.Escape:
                ClearSelection();
                ApplyCursorToFaces();
                break;
            case Key.Enter:
                ExecutePrimary();
                break;
            case Key.A when !control && !alt:
                ExecuteIfPossible(_board.AssignPersonCommand);
                break;
            case Key.Delete:
                if (!_board.IsLoose)
                    ExecuteSculpt(_board.RemoveCommand);
                break;
            case Key.I when !control && !alt:
                ExecuteSculpt(_board.IgnoreCommand);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void ExecutePrimary()
    {
        if (_board.IsSuggestion)
            ExecuteIfPossible(_board.ConfirmCommand);
        else
            ExecuteIfPossible(_board.AssignPersonCommand);
    }

    private void ExecuteSculpt(ICommand command)
    {
        BoardFaceItem? cursor = _focusedIndex >= 0 && _focusedIndex < _board.Faces.Count
            ? _board.Faces[_focusedIndex]
            : null;

        if (!command.CanExecute(cursor))
            return;

        command.Execute(cursor);
        ClearSelection();
        ApplyCursorToFaces();
    }

    private static void ExecuteIfPossible(ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private bool IsWithinGrid(object? source)
    {
        if (source is not DependencyObject node)
            return false;

        DependencyObject? current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, FacesGrid))
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void MoveFocus(int delta, bool extend)
    {
        int count = _board.Faces.Count;
        if (count == 0)
            return;

        int current = _focusedIndex < 0 ? 0 : _focusedIndex;
        MoveFocusTo(Math.Clamp(current + delta, 0, count - 1), extend);
    }

    private void MoveFocusTo(int index, bool extend)
    {
        int count = _board.Faces.Count;
        if (count == 0)
            return;

        index = Math.Clamp(index, 0, count - 1);
        if (extend && _focusedIndex >= 0)
        {
            SelectRange(_focusedIndex, index);
        }
        else
        {
            ClearSelection();
            _board.Faces[index].IsSelected = true;
        }

        _focusedIndex = index;
        ApplyCursorToFaces();
        _facePanel?.BringIntoView(index);
    }

    private void OpenFocused()
    {
        if (_board.Faces.Count == 0)
            return;

        int index = _focusedIndex < 0 ? 0 : Math.Clamp(_focusedIndex, 0, _board.Faces.Count - 1);
        _board.OpenPhotoCommand.Execute(_board.Faces[index]);
    }

    private void SelectAll()
    {
        foreach (BoardFaceItem item in _board.Faces)
            item.IsSelected = true;
        ApplyCursorToFaces();
    }

    private void ClearSelection()
    {
        foreach (BoardFaceItem item in _board.Faces)
            item.IsSelected = false;
    }

    private void SelectRange(int from, int to)
    {
        if (from > to)
            (from, to) = (to, from);

        for (int i = 0; i < _board.Faces.Count; i++)
            _board.Faces[i].IsSelected = i >= from && i <= to;
    }

    private void ApplyCursorToFaces()
    {
        if (_focusedIndex >= _board.Faces.Count)
            _focusedIndex = _board.Faces.Count - 1;
        bool visible = FacesGrid.IsKeyboardFocusWithin;
        for (int i = 0; i < _board.Faces.Count; i++)
            _board.Faces[i].IsCursor = visible && i == _focusedIndex;
    }

    private void ClearCursorRing()
    {
        foreach (BoardFaceItem item in _board.Faces)
            item.IsCursor = false;
    }

    private int IndexOf(BoardFaceItem item)
    {
        for (int i = 0; i < _board.Faces.Count; i++)
        {
            if (ReferenceEquals(_board.Faces[i], item))
                return i;
        }
        return -1;
    }

    private double Resource(string key, double fallback) =>
        TryFindResource(key) is double value ? value : fallback;

    private sealed record FolderChoice(string? RelPath, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>Conjunto de botones visibles según el tipo de grupo.</summary>
    private sealed class BarSet
    {
        public BarSet(StackPanel panel, Button more, Rectangle? closeSeparator, Rectangle? otherSeparator,
            BoardGroupKind kind)
        {
            Panel = panel;
            More = more;
            CloseSeparator = closeSeparator;
            OtherSeparator = otherSeparator;
            Kind = kind;
        }

        public StackPanel Panel { get; }
        public Button More { get; }
        public Rectangle? CloseSeparator { get; }
        public Rectangle? OtherSeparator { get; }
        public BoardGroupKind Kind { get; }
        public List<BarAction> Actions { get; } = new();

        public BarAction Primary => Actions.First(action => action.Primary);

        public void Add(BarAction action) => Actions.Add(action);
    }

    /// <summary>Botón de la barra con lo necesario para compactarlo y reflejarlo en el menú «Más».</summary>
    private sealed class BarAction
    {
        public BarAction(Button button, string glyph, string label, string? key, int priority,
            bool primary, bool secondary, bool overflowable, string? tooltip, string family)
        {
            Button = button;
            Glyph = glyph;
            Label = label;
            Key = key;
            Priority = priority;
            Primary = primary;
            Secondary = secondary;
            Overflowable = overflowable;
            ShortLabel = tooltip;
            Family = family;
            FullStyle = button.Style;
            FullContent = button.Content;
            Keycap = FindTagged(button.Content as DependencyObject, "Keycap");
            Name = FindTagged(button.Content as DependencyObject, "PrimaryName") as TextBlock
                ?? FindTagged(button.Content as DependencyObject, "BarLabel") as TextBlock;
            if (Name is not null && Name.Tag is string nameTag && nameTag == "BarLabel")
            {
                Name.Text = label;
                Name.ToolTip = label;
            }
        }

        public Button Button { get; }
        public string Glyph { get; }
        public string Label { get; }
        public string? Key { get; }
        public int Priority { get; }
        public bool Primary { get; }
        public bool Secondary { get; }
        public bool Overflowable { get; }
        public string? ShortLabel { get; }
        public string Family { get; }
        public Style FullStyle { get; }
        public object? FullContent { get; set; }
        public FrameworkElement? Keycap { get; }
        public TextBlock? Name { get; }
        public bool Overflowed { get; set; }
        public bool IconOnly { get; set; }

        private static FrameworkElement? FindTagged(DependencyObject? root, string tag)
        {
            if (root is null)
                return null;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is FrameworkElement element)
                {
                    if (element.Tag is string value && value == tag)
                        return element;
                    if (FindTagged(element, tag) is { } nested)
                        return nested;
                }
            }
            return null;
        }
    }
}
