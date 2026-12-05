using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Geo;
using Argos.Core.Settings;

namespace Argos.App.Map;

/// <summary>
/// Pestaña Mapa (tarea 68): el mapa propio en la columna izquierda de <see cref="PhotoWorkspace"/>
/// y la rejilla y la vista previa comunes a la derecha.
/// </summary>
public partial class MapView : UserControl, IScreenActivation, IDisposable
{
    private readonly AppServices _services;
    private readonly MapViewModel _viewModel;
    private readonly MapControl _map;
    private bool _loaded;

    /// <summary>Crea la pantalla sobre una colección abierta.</summary>
    public MapView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();
        _viewModel = new MapViewModel(services);
        NavigationWiring.Attach(_viewModel, services.Navigation);
        DataContext = _viewModel;
        _map = FindMapControl((DependencyObject)WorkspaceControl.LeftPane!)
            ?? throw new InvalidOperationException("La pantalla Mapa no tiene su control de mapa.");

        WorkspaceControl.Workspace = _viewModel.Workspace;
        WorkspaceControl.LeftPaneName = "Mostrar el mapa";
        WorkspaceControl.LeftCollapsible = false;
        WorkspaceControl.LeftAutoRatio = _viewModel.MapAutoRatio;
        WorkspaceControl.LeftMinWidth = 360;
        WorkspaceControl.LeftMaxWidth = 100_000;
        WorkspaceControl.LeftDefaultWidth = 360;
        WorkspaceControl.LoadLeftWidth = () => _viewModel.MapWidth;
        WorkspaceControl.SaveLeftWidth = width => _viewModel.SaveMapWidth(width);
        WorkspaceControl.ResetLeftWidth = () => _viewModel.ResetMapWidth();
        WorkspaceControl.AttachGridActionsMenu();

        _map.Thumbs = _viewModel.Thumbs;
        _map.IsDark = IsDarkTheme();
        ApplyTileSource(_map.IsDark ? TileSource.Dark : TileSource.Light);
        _map.DescribeCluster = _viewModel.DescribeCluster;
        _map.ViewportChanged += (_, viewport) => _viewModel.OnViewportChanged(viewport);
        _map.Settled += (_, viewport) => BackgroundTask.Run(
            _viewModel.OnViewportSettledAsync(viewport), _services,
            "No puedo actualizar el mapa", "No se han podido leer las fotos de la zona");
        _map.ClusterActivated += (_, cluster) => BackgroundTask.Run(
            _viewModel.SelectClusterAsync(cluster), _services,
            "No puedo elegir el grupo", "No se han podido leer las fotos del grupo");
        _map.PhotoActivated += (_, photoId) => BackgroundTask.Run(
            _viewModel.SelectPhotoAsync(photoId), _services,
            "No puedo elegir la foto", "No se han podido leer los datos de la foto");
        _map.SelectionCleared += (_, _) => BackgroundTask.Run(
            _viewModel.ClearClusterAsync(), _services,
            "No puedo quitar la selección", "No se ha podido volver a las fotos de la zona");
        _map.TilesStateChanged += (_, _) => _viewModel.SetTileState(_map.IsOffline, _map.HasTiles);
        _map.ClusterLevelChanged += (_, _) => BackgroundTask.Run(
            _viewModel.ClearClusterAsync(), _services,
            "No puedo quitar la selección", "No se ha podido volver a las fotos de la zona");
        _map.Loaded += (_, _) =>
        {
            _viewModel.SetTileState(_map.IsOffline, _map.HasTiles);
            ApplyMapState();
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.MapSelectionChanged += (_, _) => ApplyMapSelection();
        _viewModel.ClusterDescriptionChanged += (_, _) => _map.RefreshHoverDescription();
        _viewModel.FitAllRequested += (_, _) => _map.FitAll();
        _viewModel.ZoomInRequested += (_, _) => _map.ZoomIn();
        _viewModel.ZoomOutRequested += (_, _) => _map.ZoomOut();
        _viewModel.RestoreViewRequested += (_, view) => _map.RestoreView(view.Lat, view.Lon, view.Zoom);
        _viewModel.Workspace.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewPanelViewModel.IsOpen))
            {
                WorkspaceControl.LeftAutoRatio = _viewModel.MapAutoRatio;
                WorkspaceControl.RefreshLeftWidth();
            }
        };

        Loaded += (_, _) => EnsureLoaded();
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                _viewModel.SetActive(false);
        };
        _services.SettingsChanged += OnSettingsChanged;
        _services.SessionChanged += OnSessionChanged;
    }

    /// <summary>Al volver a la pestaña, recarga solo si el catálogo cambió.</summary>
    public void OnActivated()
    {
        if (!_loaded)
        {
            EnsureLoaded();
            return;
        }

        _viewModel.OnActivated(_services.CatalogVersion);
    }

    private void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        _viewModel.SetActive(true);
        BackgroundTask.Run(_viewModel.ReloadAsync(), _services,
            "No puedo cargar el mapa", "No se han podido leer las ubicaciones de las fotos");
        ApplyMapState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Dispose();

    /// <summary>Suelta el mapa y su rejilla al cambiar de colección, sin esperar a <c>Unloaded</c> (tarea 157).</summary>
    public void Dispose()
    {
        _services.SettingsChanged -= OnSettingsChanged;
        _services.SessionChanged -= OnSessionChanged;
        _viewModel.SetActive(false);
        _viewModel.Dispose();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        bool dark = IsDarkTheme();
        if (dark == _map.IsDark && _map.Tiles is not null)
            return;

        _map.RefreshTheme(dark);
        ApplyTileSource(dark ? TileSource.Dark : TileSource.Light);
        _viewModel.SetTileState(_map.IsOffline, _map.HasTiles);
    }

    // Al abrir o cerrar colección, AppServices libera los almacenes de teselas: el mapa tiene que
    // pedir los de la colección nueva o se queda con los liberados y pinta teselas en blanco.
    private void OnSessionChanged(object? sender, EventArgs e)
    {
        ApplyTileSource(IsDarkTheme() ? TileSource.Dark : TileSource.Light);
        _viewModel.SetTileState(_map.IsOffline, _map.HasTiles);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapViewModel.Index))
            ApplyMapState();
        else if (e.PropertyName == nameof(MapViewModel.HeaderSubtitle))
            _viewModel.Workspace.PublishStatus();
    }

    /// <summary>Pasa el índice y la vista del ViewModel al control.</summary>
    private void ApplyMapState()
    {
        if (!ReferenceEquals(_map.Index, _viewModel.Index))
        {
            _map.Index = _viewModel.Index;
            if (_viewModel.Index is not null)
            {
                if (_viewModel.NeedsFitAll)
                    _map.FitAll(false);
                else
                    _map.RestoreView(_viewModel.ViewLat, _viewModel.ViewLon, _viewModel.ViewZoom);
            }
        }

        ApplyMapSelection();
    }

    private void ApplyMapSelection() =>
        _map.SetSelection(_viewModel.SelectedClusterId, _viewModel.SelectedPhotoId,
            _viewModel.SelectedPhotoLat, _viewModel.SelectedPhotoLon);

    private static MapControl? FindMapControl(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is MapControl map)
                return map;
            if (FindMapControl(child) is { } found)
                return found;
        }

        return null;
    }

    private bool IsDarkTheme() => _services.Settings.Theme switch
    {
        ThemeChoice.Dark => true,
        ThemeChoice.Light => false,
        _ => ThemeManager.SystemPrefersDark(),
    };

    private void OnOpenStreetMapClick(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.openstreetmap.org/copyright");

    private void OnEsriClick(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.esri.com/en-us/legal/copyright-trademarks");

    private void ApplyTileSource(TileSource source)
    {
        _map.LabelTiles = source.Labels is null ? null : _services.GetTileStore(source.Labels);
        _map.DetailTiles = source.Detail is null ? null : _services.GetTileStore(source.Detail);
        _map.Tiles = _services.GetTileStore(source);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo abrir '{url}': {ex.Message}");
        }
    }
}
