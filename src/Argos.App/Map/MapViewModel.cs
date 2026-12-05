using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Geo;
using Argos.Core.Metadata;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CoreGpsProgress = Argos.Core.Metadata.GpsProgress;

namespace Argos.App.Map;

/// <summary>Fotos y texto de la cabecera del mapa.</summary>
public sealed record MapHeader(string Title, string Subtitle, string? Tooltip);

/// <summary>
/// Pantalla Mapa (tarea 68): índice de agrupación de las fotos con GPS, vista del mapa, rejilla y
/// vista previa compartidas con Carpetas y el estado del historial. La lectura de GPS pendiente se
/// lanza aquí, en segundo plano, la primera vez que se entra en una colección con fotos sin leer.
/// </summary>
public partial class MapViewModel : ObservableObject, INavigationStateSource, IDisposable
{
    private const string ViewKey = "map.view";
    private const string WidthKey = "map.width";
    private const string PreviewOpenKey = "map.previewOpen";
    private const string SortKey = "map.sort";
    private static readonly CultureInfo Spanish = new("es-ES");
    private static readonly TimeSpan GpsReloadInterval = TimeSpan.FromSeconds(2);

    private readonly AppServices _services;
    private readonly Dictionary<long, string> _descriptions = new();
    private readonly HashSet<long> _descriptionLoads = new();
    private Task _pending = Task.CompletedTask;
    private Task _gpsTask = Task.CompletedTask;
    private CancellationTokenSource? _gpsCts;
    private ClusterIndex? _index;
    private GeoPoint[] _points = Array.Empty<GeoPoint>();
    private IReadOnlyList<long> _visibleIds = Array.Empty<long>();
    private GeoCluster? _selectedCluster;
    private IReadOnlyList<long> _selectedIds = Array.Empty<long>();
    private string? _selectedYears;
    private bool _gpsAttempted;
    private bool _gpsPaused;
    private bool _gpsFinished;
    private int _pendingGpsTotal;
    private double _mapWidth;
    private double _viewLat = 20;
    private double _viewLon;
    private double _viewZoom = MapViewport.ZoomMin;
    private bool _hasView;
    private bool _disposed;
    private bool _photosDirty;
    private readonly PhotosChangedCoalescer _photosCoalescer = new();
    private int _loadToken;

    /// <summary>La pantalla está visible; oculta, solo marca los avisos como pendientes.</summary>
    internal bool IsActive { get; private set; } = System.Windows.Application.Current is null;

    /// <summary>Crea la pantalla sobre una colección abierta.</summary>
    public MapViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
        // Vista previa propia del Mapa, oculta por omisión (tarea-68 §3.1).
        Workspace = new PhotoWorkspaceViewModel(services, PreviewOpenKey, previewOpenByDefault: false)
        {
            AlwaysShowFolderLink = true,
            AutoApplyOnFilterChange = false,
        };
        Workspace.OpenFolderAction = (folder, photoId) => _services.Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPath = folder, IncludeSubfolders = false },
            SelectPhotoId = photoId,
        });
        Workspace.StateChanged += (_, _) => NavigationChanged?.Invoke(this, EventArgs.Empty);
        Workspace.SelectionChanged += (_, _) => UpdateCurrentStep();
        Workspace.ViewerRequested += (_, _) => ViewerRequested?.Invoke(this, EventArgs.Empty);
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoWorkspaceViewModel.CanOpenSelectedFolder)
                or nameof(PhotoWorkspaceViewModel.ShowSelectedFolderAsText)
                or nameof(PhotoWorkspaceViewModel.ContentIndexEmpty))
            {
                OnPropertyChanged(e.PropertyName);
            }
            else if (e.PropertyName == nameof(PhotoWorkspaceViewModel.PreviewOpen))
            {
                OnPropertyChanged(nameof(MapAutoRatio));
            }
        };
        Workspace.Grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoGridViewModel.ResultText) or nameof(PhotoGridViewModel.Cells))
                OnPropertyChanged(nameof(HeaderSubtitle));
            else if (e.PropertyName == nameof(PhotoGridViewModel.Sort))
                SaveSort(Workspace.Grid.Sort);
        };
        Workspace.Filter.FilterChanged += (_, _) =>
        {
            if (_disposed)
                return;
            _pending = ReloadAsync();
            BackgroundTask.Run(_pending, _services,
                "No puedo aplicar el filtro", "No se ha podido filtrar el mapa");
        };
        Workspace.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewPanelViewModel.IsOpen))
                OnPropertyChanged(nameof(MapAutoRatio));
        };

        _mapWidth = LoadWidth();
        if (LoadView() is { } saved)
        {
            _viewLat = saved.Lat;
            _viewLon = saved.Lon;
            _viewZoom = saved.Zoom;
            _hasView = true;
        }

        Workspace.Grid.Sort = LoadSort();
        _services.PhotosChanged += OnPhotosChanged;
        _services.MapPrefetchChanged += OnMapPrefetchChanged;
        OnMapPrefetchChanged(this, EventArgs.Empty);
    }

    /// <summary>Máquina compartida de rejilla, filtros, datos y vista previa.</summary>
    public PhotoWorkspaceViewModel Workspace { get; }

    /// <summary>Rejilla de miniaturas.</summary>
    public PhotoGridViewModel Grid => Workspace.Grid;

    /// <summary>Barra de filtros.</summary>
    public FilterBarViewModel Filter => Workspace.Filter;

    /// <summary>Panel «Datos de la foto».</summary>
    public InfoPanelViewModel Info => Workspace.Info;

    /// <summary>Vista previa grande.</summary>
    public PreviewPanelViewModel Preview => Workspace.Preview;

    /// <summary>Cargador de miniaturas de la sesión.</summary>
    public ThumbnailLoader? Thumbs => Workspace.Thumbs;

    /// <summary>Despachador de la interfaz; null en pruebas sin WPF.</summary>
    internal Dispatcher? Dispatcher { get; set; }

    /// <summary>Pruebas: sustituye la lectura real de GPS por una respuesta controlada.</summary>
    internal Func<IProgress<CoreGpsProgress>?, CancellationToken, Task<int>>? GpsReadHook { get; set; }

    /// <summary>Índice de agrupación vigente, o null antes de la primera lectura.</summary>
    public ClusterIndex? Index
    {
        get => _index;
        private set
        {
            _index = value;
            OnPropertyChanged(nameof(Index));
            OnPropertyChanged(nameof(HasLocations));
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Fotos con ubicación que pasan el filtro.</summary>
    public int LocatedCount { get; private set; }

    /// <summary>Fotos de la colección.</summary>
    public int PhotoCount { get; private set; }

    /// <summary>Fotos sin ubicación (o fuera del filtro).</summary>
    public int UnlocatedCount => Math.Max(0, PhotoCount - LocatedCount);

    /// <summary>Hay alguna foto con ubicación en el filtro actual.</summary>
    public bool HasLocations => LocatedCount > 0;

    /// <summary>No hay ninguna foto con ubicación y no queda ninguna por leer.</summary>
    public bool IsEmpty => !IsReadingGps && _index is not null && LocatedCount == 0 && _pendingGpsTotal == 0;

    /// <summary>Ancho guardado del mapa; <c>0</c> = proporcional automático.</summary>
    public double MapWidth => _mapWidth;

    /// <summary>Proporción automática del mapa (60 %, o 50 % con la vista previa).</summary>
    public double MapAutoRatio => Workspace.PreviewOpen ? 0.5 : 0.6;

    /// <summary>Título de la cabecera de la rejilla.</summary>
    public string HeaderTitle { get; private set; } = "Todas las fotos con ubicación";

    /// <summary>Recuento de la cabecera de la rejilla.</summary>
    public string HeaderSubtitle { get; private set; } = string.Empty;

    /// <summary>ToolTip del recuento.</summary>
    public string? HeaderTooltip { get; private set; }

    /// <summary>«Ver toda la zona», o null si no hay grupo elegido.</summary>
    public string? HeaderLinkText => _selectedCluster is not null || _selectedIds.Count > 0 && SelectedPhotoId is not null
        ? "Ver toda la zona"
        : null;

    /// <summary>Comando del enlace «Ver toda la zona».</summary>
    public IRelayCommand HeaderLinkCommand => ClearClusterCommand;

    /// <summary>Grupo cuyas fotos enseña la rejilla, o null si es la zona visible.</summary>
    public GeoCluster? SelectedCluster => _selectedCluster;

    /// <summary>Identificador del grupo elegido, o null.</summary>
    public long? SelectedClusterId => _selectedCluster?.ClusterId;

    /// <summary>Foto elegida (la primera del grupo, o una foto suelta).</summary>
    public long? SelectedPhotoId { get; private set; }

    /// <summary>Latitud de la foto elegida, para pintar el punto ámbar.</summary>
    public double? SelectedPhotoLat { get; private set; }

    /// <summary>Longitud de la foto elegida.</summary>
    public double? SelectedPhotoLon { get; private set; }

    /// <summary>Fotos que enseña la rejilla cuando no hay grupo elegido.</summary>
    public IReadOnlyList<long> VisiblePhotoIds => _visibleIds;

    /// <summary>Centro de la vista, para restaurarla e ir Atrás.</summary>
    public double ViewLat => _viewLat;

    /// <summary>Longitud del centro.</summary>
    public double ViewLon => _viewLon;

    /// <summary>Zoom de la vista.</summary>
    public double ViewZoom => _viewZoom;

    /// <summary>Hay que encuadrar todas las fotos en cuanto el control tenga tamaño.</summary>
    public bool NeedsFitAll => !_hasView;

    /// <summary>Se está leyendo el GPS pendiente.</summary>
    public bool IsReadingGps { get; private set; }

    /// <summary>Lectura de GPS en pausa.</summary>
    public bool IsGpsPaused => _gpsPaused;

    /// <summary>La lectura de GPS terminó con fotos.</summary>
    public bool GpsFinished => _gpsFinished;

    /// <summary>Fotos leídas.</summary>
    public int GpsDone { get; private set; }

    /// <summary>Fotos por leer.</summary>
    public int GpsTotal { get; private set; }

    /// <summary>Progreso de la lectura entre 0 y 1.</summary>
    public double GpsProgress => GpsTotal <= 0 ? 0 : Math.Clamp((double)GpsDone / GpsTotal, 0, 1);

    /// <summary>Texto de la placa de progreso.</summary>
    public string? GpsStatusText { get; private set; }

    /// <summary>El servidor de teselas no responde.</summary>
    public bool IsOffline { get; private set; }

    /// <summary>Ya hay alguna tesela pintada.</summary>
    public bool HasTiles { get; private set; }

    /// <summary>Texto de la atribución cuando no hay ninguna tesela.</summary>
    public bool ShowNaturalEarth => !HasTiles;

    /// <summary>Se está preparando el mapa sin conexión en segundo plano.</summary>
    public bool ShowMapPrefetch => MapPrefetchStatusText is not null;

    /// <summary>«Preparando mapa sin conexión: N de M», el motivo de un fallo de escritura, o null.</summary>
    public string? MapPrefetchStatusText { get; private set; }

    /// <summary>Avance de la precarga entre 0 y 1.</summary>
    public double MapPrefetchProgress { get; private set; }

    /// <summary>Texto de la barra de estado.</summary>
    public string StatusText => _selectedIds.Count > 0
        ? (_selectedIds.Count == 1 ? "1 foto" : $"{_selectedIds.Count} fotos")
        : HasLocations
            ? $"{LocatedCount.ToString("N0", Spanish)} fotos con ubicación"
            : string.Empty;

    /// <summary>Eventos que la vista conecta con el control del mapa.</summary>
    public event EventHandler? FitAllRequested;

    /// <summary>Acercar un nivel.</summary>
    public event EventHandler? ZoomInRequested;

    /// <summary>Alejar un nivel.</summary>
    public event EventHandler? ZoomOutRequested;

    /// <summary>Restaurar una vista sin vuelo.</summary>
    public event EventHandler<(double Lat, double Lon, double Zoom)>? RestoreViewRequested;

    /// <summary>La selección del mapa cambió (grupo o foto elegida).</summary>
    public event EventHandler? MapSelectionChanged;

    /// <summary>Ya está cargada la descripción de un grupo (ToolTip del marcador).</summary>
    public event EventHandler? ClusterDescriptionChanged;

    /// <summary>La vista abre el visor con la selección actual de la rejilla.</summary>
    public event EventHandler? ViewerRequested;

    /// <inheritdoc />
    public event EventHandler? NavigationChanged;

    /// <summary>Carga o recarga el índice y, si procede, lanza la lectura de GPS pendiente.</summary>
    public Task ReloadAsync() => _disposed ? Task.CompletedTask : _pending = LoadAsync();

    /// <summary>Espera a la carga pendiente; lo usan las pruebas.</summary>
    internal Task WaitForPendingAsync() => _pending;

    /// <summary>Espera a la lectura de GPS lanzada; lo usan las pruebas.</summary>
    internal Task WaitForGpsAsync() => _gpsTask;

    /// <summary>Espera antes de retirar el aviso de «listo»; las pruebas lo ponen a cero.</summary>
    internal TimeSpan GpsFinishDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Recalcula las fotos de la zona visible y las pone en la rejilla.</summary>
    public async Task ShowVisiblePhotosAsync()
    {
        if (_disposed || _selectedCluster is not null || SelectedPhotoId is not null)
            return;

        await RefreshVisiblePhotosAsync(updateGrid: true).ConfigureAwait(true);
    }

    /// <summary>Guarda la vista que acaba de dejar el control y recalcula la rejilla.</summary>
    public async Task OnViewportSettledAsync(MapViewport viewport)
    {
        if (_disposed)
            return;

        SetViewer(viewport);
        // Solo un gesto (o Restore) fija la vista: el primer resize no debe impedir «Ver todas».
        _hasView = true;
        QueueSaveView();
        await RefreshVisiblePhotosAsync(updateGrid: _selectedCluster is null && SelectedPhotoId is null)
            .ConfigureAwait(true);
        UpdateCurrentStep();
    }

    /// <summary>Guarda el centro y el zoom mientras se mueve el mapa (sin tocar la rejilla).</summary>
    public void OnViewportChanged(MapViewport viewport)
    {
        if (_disposed)
            return;

        SetViewer(viewport);
    }

    /// <summary>Elige un grupo: la rejilla enseña solo sus fotos.</summary>
    public async Task SelectClusterAsync(GeoCluster cluster)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        if (_disposed)
            return;

        _selectedCluster = cluster;
        _selectedIds = Index?.GetPhotoIds(cluster.ClusterId) ?? new[] { cluster.RepresentativePhotoId };
        _selectedYears = await LoadYearsAsync(_selectedIds).ConfigureAwait(true);
        SelectedPhotoId = _selectedIds.FirstOrDefault();
        SetSelectedPhotoPoint();
        await ApplyGridAsync(_selectedIds, selectFirst: true).ConfigureAwait(true);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Elige una foto suelta.</summary>
    public async Task SelectPhotoAsync(long photoId)
    {
        if (_disposed)
            return;

        _selectedCluster = null;
        _selectedIds = new[] { photoId };
        _selectedYears = null;
        SelectedPhotoId = photoId;
        SetSelectedPhotoPoint();
        await ApplyGridAsync(_selectedIds, selectFirst: true).ConfigureAwait(true);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Vuelve a «fotos de esta zona».</summary>
    public async Task ClearClusterAsync()
    {
        if (_disposed || (_selectedCluster is null && SelectedPhotoId is null))
            return;

        _selectedCluster = null;
        _selectedIds = Array.Empty<long>();
        _selectedYears = null;
        SelectedPhotoId = null;
        SelectedPhotoLat = null;
        SelectedPhotoLon = null;

        // Al volver a la zona se recalculan sus fotos una sola vez, con el encuadre actual.
        await RefreshVisiblePhotosAsync(updateGrid: false).ConfigureAwait(true);
        await ApplyGridAsync(_visibleIds, selectFirst: false).ConfigureAwait(true);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Comando «Ver todas»: encuadra todas las fotos y quita el grupo elegido.</summary>
    [RelayCommand]
    private async Task FitAllAsync()
    {
        await ClearClusterAsync().ConfigureAwait(true);
        FitAllRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Comando «Acercar».</summary>
    [RelayCommand]
    private void ZoomIn() => ZoomInRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Comando «Alejar».</summary>
    [RelayCommand]
    private void ZoomOut() => ZoomOutRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Comando «Ver toda la zona».</summary>
    [RelayCommand]
    private Task ClearCluster() => ClearClusterAsync();

    /// <summary>Pausa o reanuda la lectura de GPS.</summary>
    [RelayCommand]
    private Task ToggleGpsPause() => _gpsPaused ? ResumeGpsAsync() : PauseGpsAsync();

    /// <summary>Pausa la lectura de GPS (se reanuda desde la barra de estado).</summary>
    public Task PauseGpsAsync()
    {
        if (!IsReadingGps || _gpsCts is null)
            return Task.CompletedTask;

        _gpsPaused = true;
        _gpsCts.Cancel();
        OnPropertyChanged(nameof(IsGpsPaused));
        return _gpsTask;
    }

    /// <summary>Reanuda la lectura de GPS pendiente; espera a que la tarea pausada termine.</summary>
    public async Task ResumeGpsAsync()
    {
        _gpsPaused = false;
        OnPropertyChanged(nameof(IsGpsPaused));

        Task previous = _gpsTask;
        if (!previous.IsCompleted)
        {
            try
            {
                await previous.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"La lectura de ubicaciones anterior terminó con error: {ex.Message}");
            }
        }

        await StartGpsReadAsync(force: true).ConfigureAwait(true);
    }

    /// <summary>Lanza la lectura de GPS pendiente; no hace nada si ya se intentó en esta vista.</summary>
    internal Task StartGpsReadAsync(bool force = false)
    {
        if (_disposed || (!force && _gpsAttempted))
            return _gpsTask;
        if (_services.Session is not { ReadOnly: false })
            return Task.CompletedTask;

        _gpsAttempted = true;
        if (GpsReadHook is null)
        {
            MetadataSyncHost? metadata = _services.Metadata;
            if (metadata is null)
                return Task.CompletedTask;

            // Sin ExifTool no hay nada que leer: se enseña el aviso del host y no se lanza nada.
            if (metadata.Warning is { } warning)
            {
                GpsStatusText = warning;
                _gpsFinished = true;
                GpsDone = 0;
                GpsTotal = _pendingGpsTotal;
                NotifyGps();
                return Task.CompletedTask;
            }
        }

        _gpsCts?.Dispose();
        _gpsCts = new CancellationTokenSource();
        IsReadingGps = true;
        _gpsFinished = false;
        GpsTotal = _pendingGpsTotal;
        GpsDone = 0;
        GpsStatusText = "Buscando dónde se hizo cada foto";
        NotifyGps();
        _gpsTask = RunGpsAsync(_gpsCts.Token);
        return _gpsTask;
    }

    /// <summary>Describe un grupo para el ToolTip del marcador, sin tocar la base en el hilo de interfaz.</summary>
    public string DescribeCluster(GeoCluster cluster)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        long id = cluster.ClusterId;
        if (_descriptions.TryGetValue(id, out string? cached))
            return cached;

        if (_descriptionLoads.Add(id))
            BackgroundTask.Run(LoadDescriptionAsync(cluster), _services,
                "No puedo describir el grupo", "No se han podido leer los datos de las fotos");

        return cluster.Count <= 1 ? "1 foto" : CountText(cluster.Count);
    }

    private async Task LoadDescriptionAsync(GeoCluster cluster)
    {
        long id = cluster.ClusterId;
        string text;
        try
        {
            if (cluster.Count <= 1)
            {
                (string? name, string? taken) = await BackgroundTask.OffUiAsync(Dispatcher,
                    () => ReadPhotoDescription(cluster.RepresentativePhotoId)).ConfigureAwait(true);
                string date = FormatDate(taken) ?? "sin fecha";
                text = name is null ? date : $"{name} · {date}";
            }
            else
            {
                long[] ids = await BackgroundTask.OffUiAsync(Dispatcher,
                    () => Index?.GetPhotoIds(id).ToArray() ?? Array.Empty<long>()).ConfigureAwait(true);
                string years = await LoadYearsAsync(ids).ConfigureAwait(true) ?? "sin fecha";
                text = $"{CountText(cluster.Count)} · {years}";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo describir el grupo {id}: {ex.Message}");
            text = cluster.Count <= 1 ? "1 foto" : CountText(cluster.Count);
        }

        _descriptionLoads.Remove(id);
        if (_disposed)
            return;

        _descriptions[id] = text;
        ClusterDescriptionChanged?.Invoke(this, EventArgs.Empty);
    }

    private (string? Name, string? Taken) ReadPhotoDescription(long photoId) =>
        _services.TryWithDatabase(session =>
        {
            string? name = session.Db.Catalog.GetPhoto(photoId)?.FileName;
            string? taken = session.Db.Catalog.GetTakenByIds(new[] { photoId }).GetValueOrDefault(photoId);
            return (name, taken);
        });

    /// <summary>Guarda el ancho del mapa al soltar el divisor (0 = automático).</summary>
    public void SaveMapWidth(double width)
    {
        _mapWidth = width <= 0 ? 0 : Math.Max(360, width);
        _services.ViewState.SetDivider(WidthKey, _mapWidth);
        OnPropertyChanged(nameof(MapWidth));
    }

    /// <summary>Vuelve al ancho proporcional automático.</summary>
    public void ResetMapWidth()
    {
        _mapWidth = 0;
        _services.ViewState.SetDivider(WidthKey, 0);
        OnPropertyChanged(nameof(MapWidth));
    }

    /// <summary>Actualiza el estado de red y teselas que publica el control.</summary>
    public void SetTileState(bool offline, bool hasTiles)
    {
        if (IsOffline == offline && HasTiles == hasTiles)
            return;

        IsOffline = offline;
        HasTiles = hasTiles;
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(HasTiles));
        OnPropertyChanged(nameof(ShowNaturalEarth));
    }

    private void OnMapPrefetchChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        MapPrefetchState? state = _services.MapPrefetch;
        string? text = state switch
        {
            { Error: { } error } => $"No se pudo guardar el mapa sin conexión: {error}",
            { Running: true, Total: > 0 } =>
                $"Preparando mapa sin conexión: {state.Done.ToString("N0", Spanish)} de {state.Total.ToString("N0", Spanish)}",
            _ => null,
        };
        double progress = state is { Running: true, Total: > 0 }
            ? Math.Clamp((double)state.Done / state.Total, 0, 1)
            : 0;

        if (string.Equals(MapPrefetchStatusText, text, StringComparison.Ordinal)
            && Math.Abs(MapPrefetchProgress - progress) < 1e-9)
        {
            return;
        }

        MapPrefetchStatusText = text;
        MapPrefetchProgress = progress;
        OnPropertyChanged(nameof(MapPrefetchStatusText));
        OnPropertyChanged(nameof(MapPrefetchProgress));
        OnPropertyChanged(nameof(ShowMapPrefetch));
    }

    /// <summary>Vuelve a cargar si había avisos pendientes o el catálogo cambió mientras estaba oculta.</summary>
    public void OnActivated(long catalogVersion)
    {
        if (_disposed)
            return;

        IsActive = true;
        bool dirty = _photosDirty;
        _photosDirty = false;
        if (dirty || _loadedVersion != catalogVersion)
        {
            _loadedVersion = catalogVersion;
            StartReload();
        }
    }

    /// <summary>La vista avisa de que la pantalla se oculta.</summary>
    internal void SetActive(bool active) => IsActive = active;

    private void StartReload()
    {
        _pending = ReloadAsync();
        BackgroundTask.Run(_pending, _services,
            "No puedo actualizar el mapa", "No se han podido leer las ubicaciones");
    }

    private long _loadedVersion = -1;

    /// <inheritdoc />
    public NavigationState Capture() => new()
    {
        Screen = Screen.Map,
        // La foto de la rejilla no es una elección del mapa: solo se guarda con un grupo o una
        // foto suelta elegidos de verdad.
        PhotoId = _selectedIds.Count > 0 ? SelectedPhotoId : null,
        MapLat = _viewLat,
        MapLon = _viewLon,
        MapZoom = _viewZoom,
        MapClusterId = _selectedCluster?.ClusterId,
        MapClusterPhotoIds = _selectedIds.Count == 0 ? null : _selectedIds.ToArray(),
        MapFilter = Filter.Filter,
    };

    /// <inheritdoc />
    public void Restore(NavigationState state)
    {
        if (state.MapFilter is { } filter)
            Filter.Apply(filter);

        long[] restoredIds = state.MapClusterPhotoIds?.ToArray() ?? Array.Empty<long>();
        long? restoredPhotoId = restoredIds.Length > 0 ? state.PhotoId ?? restoredIds[0] : null;
        if (state.MapLat is double lat && state.MapLon is double lon && state.MapZoom is double zoom)
        {
            _viewLat = lat;
            _viewLon = lon;
            _viewZoom = zoom;
            _hasView = true;
            RestoreViewRequested?.Invoke(this, (lat, lon, zoom));
        }

        _pending = BackgroundTask.GuardAsync(async () =>
        {
            await LoadAsync().ConfigureAwait(true);
            if (_disposed || restoredIds.Length == 0)
                return;

            // El grupo se restaura con sus fotos y, aparte, la foto elegida que guardó el paso.
            _selectedCluster = null;
            _selectedIds = restoredIds;
            _selectedYears = null;
            SelectedPhotoId = restoredPhotoId;
            SetSelectedPhotoPoint();
            await ApplyGridAsync(restoredIds, selectFirst: true).ConfigureAwait(true);
            NotifySelection();
        }, _services, "No puedo restaurar el mapa", "No se ha podido restaurar la vista del mapa");
    }

    /// <summary>Suelta la rejilla y la vista previa al descargar la pantalla.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.PhotosChanged -= OnPhotosChanged;
        _services.MapPrefetchChanged -= OnMapPrefetchChanged;
        _photosCoalescer.Dispose();
        _gpsCts?.Cancel();
        _gpsCts?.Dispose();
        Workspace.Dispose();
    }

    /// <summary>
    /// Al cambiar fotos (por ejemplo, al leer o corregir coordenadas) se rehace el índice de
    /// puntos. El aviso puede llegar de un hilo de fondo; <see cref="LoadAsync"/> descarta las
    /// lecturas viejas con su token.
    /// </summary>
    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids) =>
        _services.Post(() =>
        {
            if (_disposed)
                return;

            _photosDirty = true;
            if (!IsActive)
                return;

            _photosCoalescer.Schedule(async () =>
            {
                if (_disposed || !IsActive)
                    return;

                _photosDirty = false;
                await ReloadAsync().ConfigureAwait(true);
            });
            _pending = _photosCoalescer.Pending;
            BackgroundTask.Run(_pending, _services, "No puedo actualizar el mapa",
                "No se han podido releer las ubicaciones de las fotos");
        });

    // ------------------------------------------------------------------ Lectura

    private async Task LoadAsync()
    {
        if (_disposed || _services.Session is null)
            return;

        int token = Interlocked.Increment(ref _loadToken);
        PhotoFilter filter = Filter.Filter;
        Snapshot snapshot = await BackgroundTask.OffUiAsync(Dispatcher, () => ReadSnapshot(filter)).ConfigureAwait(true);
        if (token != Volatile.Read(ref _loadToken) || _disposed)
            return;

        _loadedVersion = _services.CatalogVersion;
        _points = snapshot.Points;
        // El índice anterior (y sus grupos) deja de existir: una selección vieja no se puede
        // consultar y haría fallar IsSamePoint.
        ResetSelection();
        _descriptions.Clear();
        _descriptionLoads.Clear();
        Index = snapshot.Index;
        LocatedCount = snapshot.Index.Count;
        PhotoCount = snapshot.PhotoCount;
        _pendingGpsTotal = snapshot.PendingGps;

        OnPropertyChanged(nameof(LocatedCount));
        OnPropertyChanged(nameof(PhotoCount));
        OnPropertyChanged(nameof(UnlocatedCount));
        OnPropertyChanged(nameof(HasLocations));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(StatusText));

        _visibleIds = _hasView
            ? await ComputeVisibleIdsAsync().ConfigureAwait(true)
            : _points.Select(point => point.PhotoId).ToArray();
        if (token != Volatile.Read(ref _loadToken) || _disposed)
            return;
        await ApplyGridAsync(_visibleIds, selectFirst: false).ConfigureAwait(true);
        UpdateHeader();

        if (!HasLocations && IsEmpty)
            ApplyNoLocationEmptyState();
        else if (Filter.Filter.IsEmpty && Grid.EmptyTitle.Length > 0)
            Grid.EmptyTitle = string.Empty;

        if (!_gpsAttempted && snapshot.PendingGps > 0)
        {
            BackgroundTask.Run(StartGpsReadAsync(), _services,
                "No puedo leer las ubicaciones", "No se han podido leer las ubicaciones de las fotos");
        }
    }

    private Snapshot ReadSnapshot(PhotoFilter filter)
    {
        IReadOnlyList<GeoPoint> points = _services.TryWithDatabase(session =>
            session.Db.Catalog.GetGeoPoints(filter.IsEmpty ? null : filter)) ?? Array.Empty<GeoPoint>();
        int total = _services.TryWithDatabase(session => session.Db.Catalog.CountPhotos());
        int pendingGps = _services.TryWithDatabase(session => session.Db.Catalog.CountPhotosWithoutGps());
        return new Snapshot(points.ToArray(), new ClusterIndex(points), total, pendingGps);
    }

    private async Task ApplyGridAsync(IReadOnlyList<long> ids, bool selectFirst)
    {
        if (_services.Session is null)
            return;

        PhotoFilter filter = Filter.Filter with { RestrictToPhotoIds = ids.ToArray() };
        await Workspace.ApplyAsync(filter, selectFirst ? ids.FirstOrDefault() : null).ConfigureAwait(true);

        if (selectFirst && Grid.Selection.Count == 0 && Grid.Cells.Count > 0)
            Grid.SelectSingle(Grid.Cells[0]);

        if (ids.Count == 0 && _selectedCluster is null && SelectedPhotoId is null)
        {
            Grid.EmptyTitle = "No hay fotos en esta zona";
            Grid.EmptyMessage = "Aleja el mapa o pulsa «Ver todas» para volver a verlas todas.";
            Grid.EmptyHasFilters = false;
        }
    }

    private void ApplyNoLocationEmptyState()
    {
        Grid.EmptyTitle = string.Empty;
        Grid.EmptyMessage = "Aquí saldrán las fotos de la zona que mires en el mapa.";
        Grid.EmptyHasFilters = false;
    }

    private async Task RefreshVisiblePhotosAsync(bool updateGrid)
    {
        IReadOnlyList<long> ids = await ComputeVisibleIdsAsync().ConfigureAwait(true);
        if (_disposed)
            return;

        _visibleIds = ids;
        if (updateGrid && _selectedCluster is null && SelectedPhotoId is null)
            await ApplyGridAsync(ids, selectFirst: false).ConfigureAwait(true);
        UpdateHeader();
    }

    private Task<IReadOnlyList<long>> ComputeVisibleIdsAsync()
    {
        ClusterIndex? index = _index;
        if (index is null)
            return Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());

        (double west, double south, double east, double north) = CurrentBounds();
        return BackgroundTask.OffUiAsync(Dispatcher,
            () => index.GetPhotoIdsIn(west, south, east, north));
    }

    private (double West, double South, double East, double North) CurrentBounds()
    {
        var view = new MapViewport(Math.Max(1, _boundsWidth), Math.Max(1, _boundsHeight));
        view.SetView(_viewLat, _viewLon, _viewZoom);
        return view.Bounds();
    }

    private double _boundsWidth = 1;
    private double _boundsHeight = 1;

    private void SetViewer(MapViewport viewport)
    {
        _viewLat = viewport.CenterLat;
        _viewLon = viewport.CenterLon;
        _viewZoom = viewport.Zoom;
        _boundsWidth = Math.Max(1, viewport.Width);
        _boundsHeight = Math.Max(1, viewport.Height);
    }

    private void ResetSelection()
    {
        _selectedCluster = null;
        _selectedIds = Array.Empty<long>();
        _selectedYears = null;
        SelectedPhotoId = null;
        SelectedPhotoLat = null;
        SelectedPhotoLon = null;
    }

    private void SetSelectedPhotoPoint()
    {
        if (SelectedPhotoId is not long id)
        {
            SelectedPhotoLat = null;
            SelectedPhotoLon = null;
            return;
        }

        GeoPoint point = _points.FirstOrDefault(item => item.PhotoId == id);
        if (point.PhotoId == id)
        {
            SelectedPhotoLat = point.Lat;
            SelectedPhotoLon = point.Lon;
        }
        else
        {
            SelectedPhotoLat = null;
            SelectedPhotoLon = null;
        }
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedCluster));
        OnPropertyChanged(nameof(SelectedClusterId));
        OnPropertyChanged(nameof(SelectedPhotoId));
        OnPropertyChanged(nameof(SelectedPhotoLat));
        OnPropertyChanged(nameof(SelectedPhotoLon));
        OnPropertyChanged(nameof(HeaderLinkText));
        OnPropertyChanged(nameof(StatusText));
        UpdateHeader();
        MapSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateHeader()
    {
        MapHeader header = BuildHeader();
        HeaderTitle = header.Title;
        HeaderSubtitle = header.Subtitle;
        HeaderTooltip = header.Tooltip;
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(HeaderTooltip));
        OnPropertyChanged(nameof(HeaderLinkText));
    }

    private MapHeader BuildHeader()
    {
        int visible = _visibleIds.Count;
        string count = _selectedCluster is null && SelectedPhotoId is null
            ? (visible == LocatedCount && LocatedCount > 0
                ? $"{LocatedCount.ToString("N0", Spanish)} de {PhotoCount.ToString("N0", Spanish)} fotos"
                : $"{visible.ToString("N0", Spanish)} fotos")
            : CountText(_selectedIds.Count);

        string title;
        if (_selectedCluster is not null)
        {
            bool samePoint = IsSamePoint(_selectedCluster);
            title = samePoint ? "En este punto" : "En este grupo";
            if (_selectedYears is not null)
                count = $"{count} · {_selectedYears}";
        }
        else if (SelectedPhotoId is not null)
        {
            title = "En este punto";
        }
        else if (visible == LocatedCount && LocatedCount > 0)
        {
            title = "Todas las fotos con ubicación";
        }
        else
        {
            title = "En esta zona";
        }

        string? tooltip = title == "Todas las fotos con ubicación"
            ? $"{LocatedCount.ToString("N0", Spanish)} fotos tienen ubicación; {UnlocatedCount.ToString("N0", Spanish)} no"
            : title == "En esta zona"
                ? $"{visible.ToString("N0", Spanish)} de las {LocatedCount.ToString("N0", Spanish)} fotos con ubicación"
                : null;

        if (!Filter.Filter.IsEmpty && _selectedCluster is null && _selectedIds.Count == 0)
            count = $"{count} · {visible.ToString("N0", Spanish)} de {LocatedCount.ToString("N0", Spanish)} con estos filtros";

        return new MapHeader(title, count, tooltip);
    }

    private bool IsSamePoint(GeoCluster cluster)
    {
        if (_index is null)
            return false;
        try
        {
            (double west, double south, double east, double north) = _index.GetBounds(cluster.ClusterId);
            return Math.Abs(east - west) < 1e-4 && Math.Abs(north - south) < 1e-4;
        }
        catch (InvalidOperationException)
        {
            // El índice se sustituyó y el grupo ya no existe; el título no puede ser «este punto».
            return false;
        }
    }

    private string CountText(int count) => count == 1 ? "1 foto" : $"{count.ToString("N0", Spanish)} fotos";

    private async Task<string?> LoadYearsAsync(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
            return null;

        long[] copy = ids.ToArray();
        var taken = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => session.Db.Catalog.GetTakenByIds(copy))
            ?? new Dictionary<long, string?>()).ConfigureAwait(true);
        return FormatYears(taken.Values);
    }

    private static string? FormatYears(IEnumerable<string?> taken)
    {
        var years = new List<int>();
        foreach (string? value in taken)
        {
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
                years.Add(date.Year);
        }

        if (years.Count == 0)
            return "sin fecha";
        int first = years.Min();
        int last = years.Max();
        return first == last ? first.ToString(CultureInfo.InvariantCulture)
            : $"de {first.ToString(CultureInfo.InvariantCulture)} a {last.ToString(CultureInfo.InvariantCulture)}";
    }

    private static string? FormatDate(string? taken) =>
        DateTime.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
            ? date.ToString("d 'de' MMMM 'de' yyyy", Spanish)
            : null;

    // ------------------------------------------------------------------ GPS

    private async Task RunGpsAsync(CancellationToken ct)
    {
        try
        {
            DateTime lastReload = DateTime.UtcNow;
            var progress = new Progress<CoreGpsProgress>(value =>
            {
                GpsDone = value.Done;
                GpsTotal = value.Total;
                NotifyGps();
                if (_disposed || DateTime.UtcNow - lastReload < GpsReloadInterval)
                    return;

                // Los marcadores aparecen según se lee, pero el índice se rehace como mucho cada 2 s.
                lastReload = DateTime.UtcNow;
                BackgroundTask.Run(ReloadAsync(), _services,
                    "No puedo actualizar el mapa", "No se han podido leer las ubicaciones");
            });

            int withGps = GpsReadHook is not null
                ? await GpsReadHook(progress, ct).ConfigureAwait(true)
                : await ReadPendingGpsAsync(progress, ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested || _disposed)
                return;

            GpsDone = GpsTotal;
            GpsStatusText = $"Listo: {withGps.ToString("N0", Spanish)} fotos con ubicación";
            _gpsFinished = true;
            NotifyGps();

            Task reload = ReloadAsync();
            BackgroundTask.Run(reload, _services,
                "No puedo actualizar el mapa", "No se han podido leer las ubicaciones");
            try
            {
                await reload.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo recargar el mapa tras leer el GPS: {ex.Message}");
            }

            // Ya hay coordenadas nuevas: la precarga que no pudo empezar al abrir arranca ahora.
            if (!ct.IsCancellationRequested)
                _services.RequestTilePrefetch();

            if (GpsReadHook is not null)
                _pendingGpsTotal = 0;
            if (!HasLocations)
                ApplyNoLocationEmptyState();
            await Task.Delay(GpsFinishDelay).ConfigureAwait(true);
            _gpsFinished = false;
            GpsStatusText = null;
            NotifyGps();
        }
        catch (OperationCanceledException)
        {
            if (_gpsPaused)
            {
                GpsStatusText = "Lectura en pausa";
                NotifyGps();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer las ubicaciones: {ex.Message}");
            GpsStatusText = null;
        }
        finally
        {
            IsReadingGps = false;
            NotifyGps();
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Delega la lectura en el host de metadatos, fuera del hilo de interfaz.</summary>
    private async Task<int> ReadPendingGpsAsync(IProgress<CoreGpsProgress>? progress, CancellationToken ct)
    {
        MetadataSyncHost? metadata = _services.Metadata;
        if (metadata is null)
            return 0;

        return await Task.Run(() => metadata.ReadPendingGpsAsync(progress, ct), ct).ConfigureAwait(true);
    }

    private void NotifyGps()
    {
        OnPropertyChanged(nameof(IsReadingGps));
        OnPropertyChanged(nameof(IsGpsPaused));
        OnPropertyChanged(nameof(GpsFinished));
        OnPropertyChanged(nameof(GpsDone));
        OnPropertyChanged(nameof(GpsTotal));
        OnPropertyChanged(nameof(GpsProgress));
        OnPropertyChanged(nameof(GpsStatusText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    // ------------------------------------------------------------------ Historial y ajustes

    private void UpdateCurrentStep()
    {
        if (_services.History.Current is { } current && current.Screen == Screen.Map && !_disposed)
            _services.History.ReplaceCurrent(Capture());
    }

    private void QueueSaveView()
    {
        string value = string.Join(';',
            _viewLat.ToString("R", CultureInfo.InvariantCulture),
            _viewLon.ToString("R", CultureInfo.InvariantCulture),
            _viewZoom.ToString("R", CultureInfo.InvariantCulture));
        BackgroundTask.Run(
            BackgroundTask.OffUiAsync(Dispatcher, () =>
            {
                SaveSetting(ViewKey, value);
                return true;
            }),
            _services, "No puedo guardar la vista", "No se ha podido guardar el encuadre del mapa");
    }

    private (double Lat, double Lon, double Zoom)? LoadView()
    {
        string? stored = _services.TryWithDatabase(session => session.Db.Catalog.GetSetting(ViewKey));
        if (stored is null)
            return null;

        string[] parts = stored.Split(';');
        if (parts.Length != 3
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
            || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double zoom))
        {
            return null;
        }

        return (lat, lon, zoom);
    }

    private double LoadWidth() =>
        _services.ViewState.GetDivider(WidthKey) is double width && width >= 360 ? width : 0;

    private PhotoSort LoadSort()
    {
        string? stored = _services.TryWithDatabase(session => session.Db.Catalog.GetSetting(SortKey));
        return Enum.TryParse(stored, out PhotoSort sort) ? sort : PhotoSort.DateDesc;
    }

    private void SaveSort(PhotoSort sort) => SaveSetting(SortKey, sort.ToString());

    private void SaveSetting(string key, string value)
    {
        try
        {
            _services.TryWithDatabase(session => session.Db.Catalog.SetSetting(key, value));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura no persiste; la vista sigue funcionando.
        }
    }

    private sealed record Snapshot(GeoPoint[] Points, ClusterIndex Index, int PhotoCount, int PendingGps);
}
