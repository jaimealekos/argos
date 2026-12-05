using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.Core.Geo;

namespace Argos.App.Map;

/// <summary>
/// Geometría de la vista del mapa: centro, zoom continuo y tamaño en píxeles lógicos. Proyección
/// Web Mercator compartida con <see cref="WebMercator"/>; sirve para convertir píxel ↔ coordenada,
/// anclar el zoom al cursor y encuadrar un rectángulo.
/// </summary>
public sealed class MapViewport
{
    /// <summary>Zoom mínimo de la aplicación.</summary>
    public const double ZoomMin = 2;

    /// <summary>Zoom máximo de la aplicación.</summary>
    public const double ZoomMax = 19;

    private const double TileSize = 256;

    /// <summary>Crea la vista con el mundo entero a la vista.</summary>
    public MapViewport(double width = 0, double height = 0)
    {
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
        CenterLat = 20;
        CenterLon = 0;
        Zoom = ZoomMin;
    }

    /// <summary>Latitud del centro, recortada a la proyección.</summary>
    public double CenterLat { get; private set; }

    /// <summary>Longitud del centro.</summary>
    public double CenterLon { get; private set; }

    /// <summary>Zoom continuo.</summary>
    public double Zoom { get; private set; }

    /// <summary>Ancho de la vista en píxeles lógicos.</summary>
    public double Width { get; private set; }

    /// <summary>Alto de la vista en píxeles lógicos.</summary>
    public double Height { get; private set; }

    /// <summary>Píxeles por unidad del mundo en el zoom actual.</summary>
    public double Scale => TileSize * Math.Pow(2, Zoom);

    /// <summary>Zoom mínimo real: el que hace el mundo al menos tan ancho como el mapa.</summary>
    public double MinZoom => Width <= 0 ? ZoomMin : Math.Max(ZoomMin, Math.Log2(Width / TileSize));

    /// <summary>Cambia el tamaño de la vista.</summary>
    public void Resize(double width, double height)
    {
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
        SetView(CenterLat, CenterLon, Zoom);
    }

    /// <summary>Fija centro y zoom, recortando latitud y zoom.</summary>
    public void SetView(double lat, double lon, double zoom)
    {
        CenterLat = Math.Clamp(lat, -WebMercator.MaxLat, WebMercator.MaxLat);
        CenterLon = NormalizeLon(lon);
        Zoom = Math.Clamp(zoom, MinZoom, ZoomMax);
    }

    /// <summary>Posición en pantalla de una coordenada geográfica.</summary>
    public Point ScreenOf(double lat, double lon)
    {
        (double wx, double wy) = WebMercator.ToWorld(lat, lon);
        (_, double cy) = WebMercator.ToWorld(CenterLat, CenterLon);
        double dx = Wrap(wx - WorldXOfCenter());
        return new Point(Width / 2 + dx * Scale, Height / 2 + (wy - cy) * Scale);
    }

    /// <summary>Coordenada geográfica de un punto de la pantalla.</summary>
    public (double Lat, double Lon) CoordinateOf(double x, double y)
    {
        (_, double cy) = WebMercator.ToWorld(CenterLat, CenterLon);
        double wx = WorldXOfCenter() + (x - Width / 2) / Scale;
        double wy = cy + (y - Height / 2) / Scale;
        return WebMercator.FromWorld(wx, Math.Clamp(wy, 0, 1));
    }

    /// <summary>Rectángulo visible en grados; cruza el antimeridiano cuando west &gt; east.</summary>
    public (double West, double South, double East, double North) Bounds()
    {
        if (Width <= 0 || Height <= 0)
            return (-180, -WebMercator.MaxLat, 180, WebMercator.MaxLat);

        if (Width / Scale >= 1)
        {
            (double south, _) = CoordinateOf(0, Height);
            (double north, _) = CoordinateOf(0, 0);
            return (-180, south, 180, north);
        }

        (_, double west) = CoordinateOf(0, Height / 2);
        (_, double east) = CoordinateOf(Width, Height / 2);
        (double southLat, _) = CoordinateOf(Width / 2, Height);
        (double northLat, _) = CoordinateOf(Width / 2, 0);
        return (west, southLat, east, northLat);
    }

    /// <summary>Desplaza la vista por píxeles (positivo = el contenido se mueve a la derecha/abajo).</summary>
    public void PanBy(double dx, double dy)
    {
        (_, double cy) = WebMercator.ToWorld(CenterLat, CenterLon);
        double wx = WorldXOfCenter() - dx / Scale;
        double wy = cy - dy / Scale;
        (double lat, double lon) = WebMercator.FromWorld(wx, Math.Clamp(wy, 0, 1));
        SetView(lat, lon, Zoom);
    }

    /// <summary>
    /// Cambia el zoom manteniendo fijo el punto geográfico que hay bajo <paramref name="anchor"/>.
    /// </summary>
    public void ZoomAt(double zoom, Point anchor)
    {
        (double lat, double lon) = CoordinateOf(anchor.X, anchor.Y);
        (double wx, double wy) = WebMercator.ToWorld(lat, lon);
        double next = Math.Clamp(zoom, MinZoom, ZoomMax);
        if (Math.Abs(next - Zoom) < 1e-9)
            return;

        double nextScale = TileSize * Math.Pow(2, next);
        double centerX = wx - (anchor.X - Width / 2) / nextScale;
        double centerY = wy - (anchor.Y - Height / 2) / nextScale;
        (double centerLat, double centerLon) = WebMercator.FromWorld(centerX, Math.Clamp(centerY, 0, 1));
        CenterLat = centerLat;
        CenterLon = NormalizeLon(centerLon);
        Zoom = next;
    }

    /// <summary>Encuadra un rectángulo con margen; el zoom no pasa de <paramref name="maxZoom"/>.</summary>
    public void FitBounds(double west, double south, double east, double north, double padding, double maxZoom)
    {
        double availableWidth = Math.Max(1, Width - padding * 2);
        double availableHeight = Math.Max(1, Height - padding * 2);

        (double wx1, double wy1) = WebMercator.ToWorld(north, west);
        (double wx2, double wy2) = WebMercator.ToWorld(south, east);
        double spanX = east >= west ? wx2 - wx1 : 1 - (wx1 - wx2);
        spanX = Math.Max(spanX, 1e-9);
        double spanY = Math.Max(Math.Abs(wy2 - wy1), 1e-9);
        double centerX = east >= west ? (wx1 + wx2) / 2 : Wrap(wx1 + spanX / 2);
        double centerY = (wy1 + wy2) / 2;

        double zoomX = Math.Log2(availableWidth / (spanX * TileSize));
        double zoomY = Math.Log2(availableHeight / (spanY * TileSize));
        double zoom = Math.Clamp(Math.Min(zoomX, zoomY), MinZoom, Math.Min(maxZoom, ZoomMax));
        (double lat, double lon) = WebMercator.FromWorld(centerX, Math.Clamp(centerY, 0, 1));
        SetView(lat, lon, zoom);
    }

    private double WorldXOfCenter() => WebMercator.ToWorld(CenterLat, CenterLon).X;

    private static double Wrap(double value)
    {
        value -= Math.Floor(value);
        return value >= 0.5 ? value - 1 : value;
    }

    private static double NormalizeLon(double lon)
    {
        if (double.IsNaN(lon) || double.IsInfinity(lon))
            return 0;
        lon %= 360;
        if (lon > 180)
            lon -= 360;
        else if (lon < -180)
            lon += 360;
        return lon;
    }
}

/// <summary>
/// Control propio del mapa (tarea 68): teselas raster con la del nivel superior escalada mientras
/// llega la buena, mundo vectorial de fondo, marcadores agrupados por zoom y gestos de ratón y
/// teclado. Pinta con <see cref="DrawingContext"/>, sin crear un elemento por marcador.
/// </summary>
public sealed class MapControl : FrameworkElement
{
    private const int MaxMarkers = 300;
    private const double DragThreshold = 4;
    private const double WheelStep = 0.5;
    private const double KeyPan = 96;
    private const double FitPadding = 80;
    private const double FitMaxZoom = 16;
    private const double InertiaTau = 325;
    private const double InertiaStart = 0.5;
    private const double InertiaStop = 0.02;
    private const double ClusterHysteresis = 0.15;
    private const int MaxTileRequestsPerFrame = 48;
    private const double TileLevelEpsilon = 0.0001;
    private const int LevelSwapTimeoutMilliseconds = 350;
    private const long TileMemoryBudgetBytes = 384L * 1024 * 1024;
    private const double TileOverlap = 1;
    private const int TileFailureRetrySeconds = 60;
    private const int MaxRetainedOffscreenRequests = 32;
    private const int MaxRememberedTileFailures = 256;
    private const int MarkerRefreshMilliseconds = 100;
    private const double ZoomEaseTau = 90;
    private const double MaxFrameMilliseconds = 50;
    private const double ZoomStopThreshold = 0.005;
    private const int MaxCachedCountTexts = 512;

    private readonly Dictionary<string, TileEntry> _tiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visibleTileKeys = new(StringComparer.Ordinal);
    private readonly Queue<(int Zoom, int X, int Y)> _preloadQueue = new();
    private readonly Dictionary<string, Brush> _brushes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Key, double Thickness), Pen> _pens = new();
    private readonly Dictionary<(string Text, int PixelsPerDip), FormattedText> _countTexts = new();
    private readonly Dictionary<long, MapMarker> _markers = new();
    private readonly List<MapMarker> _visibleMarkers = new();
    private readonly List<(DateTime At, Point Position)> _dragSamples = new();
    private ClusterIndex? _index;
    private int _clusterZoom = -1;
    private bool _draggedFar;
    private bool _settlePendingOnMouseDown;
    private Point _dragOrigin;
    private Point _lastPoint;
    private DateTime _lastMarkerRefresh = DateTime.MinValue;
    private double _velocityX;
    private double _velocityY;
    private bool _inertia;
    private double _targetZoom;
    private Point _zoomAnchor;
    private bool _zoomAnimating;
    private bool _flyAnimating;
    private double _flyStartLat;
    private double _flyStartLon;
    private double _flyStartZoom;
    private double _flyTargetLat;
    private double _flyTargetLon;
    private double _flyTargetZoom;
    private TimeSpan _flyStarted;
    private bool _flyStartPending;
    private TimeSpan _flyDuration;
    private DispatcherTimer? _settleTimer;
    private bool _rendering;
    private TimeSpan? _lastRenderingTime;
    private MapMarker? _hovered;
    private MapMarker? _focused;
    private bool _markerMode;
    private TileStore? _tileStore;
    private TileStore? _labelStore;
    private TileStore? _detailStore;
    private int _committedTileZoom = -1;
    private int _pendingTileZoom = -1;
    private DateTime _levelSwapStarted;
    private DispatcherTimer? _levelSwapTimer;
    private bool _quiet;
    private long _tileMemoryBudgetBytes = TileMemoryBudgetBytes;
    private long? _selectedClusterId;
    private double? _selectedPhotoLat;
    private double? _selectedPhotoLon;
    private bool _hasTiles;
    private double _markerSize = MapMarker.Size;
    private double _markerFrame = 4;
    private double _badgeHeight = 24;
    private double _badgeOffset = 8;
    private double _ringGap = 2;
    private double _ringWidth = 2;
    private double _focusOffset = 8;
    private double _hoverScale = 1.06;
    private double _dotSize = 12;
    private double _shadowOpacity = 0.55;
    private double _shadowOpacityHover = 0.80;
    private TimeSpan _markerFade = TimeSpan.FromMilliseconds(167);

    /// <summary>Reloj inyectable para probar los limitadores sin esperar.</summary>
    internal Func<DateTime> Clock { get; set; } = static () => DateTime.UtcNow;

    /// <summary>Costura de prueba: miniatura ya en caché sin construir un <see cref="ThumbnailLoader"/>.</summary>
    internal Func<long, BitmapSource?>? CachedThumbnail { get; set; }

    /// <summary>Costura de prueba: recibe el rectángulo destino de cada tesela pintada.</summary>
    internal Action<Rect>? TileDrawnForTest { get; set; }

    /// <summary>Costura de prueba: recibe cada petición de tesela en el orden en que se lanza.</summary>
    internal Action<int, int, int>? TileRequestedForTest { get; set; }

    /// <summary>Pruebas: bytes que la precarga reserva por tesela (dependen de los ppp de la pantalla).</summary>
    internal long EstimatedPreloadTileBytesForTest => EstimatedPreloadTileBytes();

    /// <summary>Costura de prueba: recibe las teselas exactas que se pintan, no las de respaldo.</summary>
    internal Action<int, int, int>? ExactTileDrawnForTest { get; set; }

    /// <summary>Presupuesto de memoria en bytes; las pruebas lo bajan para no reservar 384 MB.</summary>
    internal long TileMemoryBudgetForTest
    {
        get => _tileMemoryBudgetBytes;
        set => _tileMemoryBudgetBytes = value;
    }

    /// <summary>Expone el mapa a la accesibilidad: lectores de pantalla y automatización lo encuentran por su nombre.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    /// <summary>Crea el control vacío, listo para recibir índice y almacén de teselas.</summary>
    public MapControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        SnapsToDevicePixels = true;
        // Las miniaturas se remuestrean con calidad: al mover el mapa no titilan.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Viewport = new MapViewport();
        LoadTokens();
        Loaded += (_, _) =>
        {
            FocusVisualStyle = TryFindResource("Argos.FocusVisual.Map") as Style;
            LoadTokens();
            bool hiDpi = HiDpi;
            if (Tiles is { } tiles)
                _ = Task.Run(() => tiles.PrefetchBaseAsync(hiDpi, CancellationToken.None));
            if (LabelTiles is { } labels)
                _ = Task.Run(() => labels.PrefetchBaseAsync(hiDpi, CancellationToken.None));
            InvalidateVisual();
        };
        Unloaded += (_, _) =>
        {
            // Al volver a cargar el control, la rueda debe seguir funcionando: las animaciones
            // en curso se anulan sin tocar la vista.
            StopRendering();
            _zoomAnimating = false;
            _flyAnimating = false;
            _flyStartPending = false;
            _inertia = false;
            _settleTimer?.Stop();
            _settleTimer = null;
            CancelAllTileRequests();
            StopLevelSwapTimer();
        };
        ToolTipService.SetInitialShowDelay(this, 1000);
    }

    /// <summary>Vista actual (centro, zoom y tamaño).</summary>
    public MapViewport Viewport { get; }

    /// <summary>Índice de agrupación de las fotos con GPS.</summary>
    public ClusterIndex? Index
    {
        get => _index;
        set
        {
            _index = value;
            _markers.Clear();
            _visibleMarkers.Clear();
            _clusterZoom = -1;
            SyncZoomLevel();
            InvalidateVisual();
        }
    }

    /// <summary>Cargador de miniaturas de la sesión.</summary>
    public ThumbnailLoader? Thumbs { get; set; }

    /// <summary>Almacén de teselas del estilo del tema; al cambiar de estilo se olvida la caché en memoria.</summary>
    public TileStore? Tiles
    {
        get => _tileStore;
        set
        {
            if (ReferenceEquals(_tileStore, value))
                return;

            _tileStore = value;
            CancelAllTileRequests();
            _hasTiles = false;
            InvalidateVisual();
        }
    }

    /// <summary>Capa de nombres que se pinta sobre cada tesela, o null; al cambiarla se olvida la caché en memoria.</summary>
    public TileStore? LabelTiles
    {
        get => _labelStore;
        set
        {
            if (ReferenceEquals(_labelStore, value))
                return;

            _labelStore = value;
            CancelAllTileRequests();
            _hasTiles = false;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Almacén de la capa de detalle para los zooms por encima de <see cref="TileStore.MaxZoom"/> del
    /// origen base, o null. Sus teselas ya llevan los nombres y se recolorean al decodificarlas.
    /// </summary>
    public TileStore? DetailTiles
    {
        get => _detailStore;
        set
        {
            if (ReferenceEquals(_detailStore, value))
                return;

            _detailStore = value;
            CancelAllTileRequests();
            _hasTiles = false;
            InvalidateVisual();
        }
    }

    /// <summary>Tema oscuro: decide el velo y la opacidad de la sombra.</summary>
    public bool IsDark { get; set; } = true;

    /// <summary>Describe un grupo para su ToolTip («12 fotos · de 1989 a 1994»).</summary>
    public Func<GeoCluster, string>? DescribeCluster { get; set; }

    /// <summary>Los últimos intentos de red fallaron.</summary>
    public bool IsOffline => Tiles?.IsOffline ?? false;

    /// <summary>Ya se ha pintado alguna tesela.</summary>
    public bool HasTiles => _hasTiles;

    /// <summary>Vuelve a leer los tokens del tema y descarta pinceles y plumas congelados.</summary>
    public void RefreshTheme(bool dark)
    {
        IsDark = dark;
        LoadTokens();
        InvalidateVisual();
    }

    /// <summary>Actualiza el ToolTip si el puntero sigue encima de un marcador.</summary>
    public void RefreshHoverDescription()
    {
        if (_hovered is null || DescribeCluster is null)
            return;

        ToolTip = DescribeCluster(_hovered.Cluster);
    }

    /// <summary>La vista cambió (arrastre, zoom o vuelo).</summary>
    public event EventHandler<MapViewport>? ViewportChanged;

    /// <summary>El mapa se ha quedado quieto: es el momento de recalcular la rejilla.</summary>
    public event EventHandler<MapViewport>? Settled;

    /// <summary>Clic en un grupo que no se separa: la rejilla debe enseñar sus fotos.</summary>
    public event EventHandler<GeoCluster>? ClusterActivated;

    /// <summary>Clic en una foto suelta.</summary>
    public event EventHandler<long>? PhotoActivated;

    /// <summary>Clic en el mapa vacío o Esc: quitar el grupo elegido.</summary>
    public event EventHandler? SelectionCleared;

    /// <summary>Cambió el estado de red o si hay teselas pintadas.</summary>
    public event EventHandler? TilesStateChanged;

    /// <summary>Cambió el nivel entero de agrupación al hacer zoom.</summary>
    public event EventHandler? ClusterLevelChanged;

    /// <summary>Marcadores visibles ahora mismo; los usan las pruebas y el teclado.</summary>
    public IReadOnlyList<MapMarker> Markers => _visibleMarkers;

    /// <summary>Encuadra todas las fotos con GPS.</summary>
    public void FitAll(bool animate = true)
    {
        if (Index?.GetAllBounds() is not { } bounds)
            return;

        FlyToBounds(bounds.West, bounds.South, bounds.East, bounds.North, animate);
    }

    /// <summary>Acerca un nivel centrado en el mapa.</summary>
    public void ZoomIn() => FlyTo(Viewport.CenterLat, Viewport.CenterLon, Viewport.Zoom + 1, 200);

    /// <summary>Aleja un nivel centrado en el mapa.</summary>
    public void ZoomOut() => FlyTo(Viewport.CenterLat, Viewport.CenterLon, Viewport.Zoom - 1, 200);

    /// <summary>Vuela al encuadre de un rectángulo con margen.</summary>
    public void FlyToBounds(double west, double south, double east, double north, bool animate = true)
    {
        var target = new MapViewport(Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
        target.FitBounds(west, south, east, north, FitPadding, FitMaxZoom);
        if (animate)
        {
            FlyTo(target.CenterLat, target.CenterLon, target.Zoom, 320);
        }
        else
        {
            Viewport.SetView(target.CenterLat, target.CenterLon, target.Zoom);
            AfterViewChanged(settle: true);
        }
    }

    /// <summary>Restaura una vista guardada sin animación.</summary>
    public void RestoreView(double lat, double lon, double zoom)
    {
        Viewport.SetView(lat, lon, zoom);
        AfterViewChanged(settle: true);
    }

    /// <summary>Pruebas: desplaza el mapa como un arrastre, sin ratón.</summary>
    internal void PanForTest(double dx, double dy)
    {
        Viewport.PanBy(dx, dy);
        AfterViewChanged(settle: false);
    }

    /// <summary>Pruebas: fuerza el momento en que el mapa se queda quieto.</summary>
    internal void SettleForTest() => SettleNow();

    /// <summary>Pruebas: avanza un fotograma con el instante de composición indicado.</summary>
    internal void AdvanceFrameForTest(TimeSpan renderingTime) => AdvanceFrame(renderingTime);

    /// <summary>Pruebas: aplica un giro de rueda sin construir un evento WPF.</summary>
    internal void ZoomByWheelForTest(int delta, Point anchor) => BeginWheelZoom(delta, anchor);

    /// <summary>Pruebas: hay un settle esperando su cuenta atrás.</summary>
    internal bool HasPendingSettleForTest => _settleTimer?.IsEnabled == true;

    /// <summary>Pruebas: el control está suscrito a <see cref="CompositionTarget.Rendering"/>.</summary>
    internal bool IsRenderingForTest => _rendering;

    /// <summary>Pruebas: queda alguna animación de movimiento o de fundido en curso.</summary>
    internal bool IsAnimatingForTest => _flyAnimating || _zoomAnimating || _inertia || HasRunningVisualAnimations();

    /// <summary>Pruebas: entrega la miniatura de un marcador que la estaba esperando.</summary>
    internal void DeliverThumbnailForTest(MapMarker marker, BitmapSource? bitmap)
    {
        if (bitmap is null)
            OnThumbnailFailed(marker);
        else
            OnThumbnailReady(marker, bitmap);
    }

    /// <summary>Pruebas: un marcador de nivel nuevo no se pinta hasta tener miniatura o fallo.</summary>
    internal static bool IsMarkerPaintableForTest(MapMarker marker) => IsMarkerPaintable(marker);

    /// <summary>Pruebas: guarda una tesela ya decodificada, sin almacén ni red.</summary>
    internal void SeedTileForTest(int zoom, int x, int y, BitmapSource bitmap)
    {
        _tiles[TileKey(zoom, x, y)] = new TileEntry
        {
            Zoom = zoom,
            Bitmap = bitmap,
            Bytes = BitmapBytes(bitmap),
            LastUsed = Clock(),
        };
        TrimTiles();
    }

    /// <summary>Pruebas: pinta una tesela y devuelve si la exacta estaba.</summary>
    internal bool DrawTileForTest(int zoom, int x, int y, Rect rect, out bool drawn)
    {
        var visual = new DrawingVisual();
        using DrawingContext dc = visual.RenderOpen();
        return TryDrawTile(dc, zoom, x, y, rect, allowExact: true, out drawn);
    }

    /// <summary>Pruebas: pinta la vista actual como haría <see cref="OnRender"/>.</summary>
    internal void DrawTilesForTest()
    {
        var visual = new DrawingVisual();
        using DrawingContext dc = visual.RenderOpen();
        DrawTiles(dc, new Rect(0, 0, Viewport.Width, Viewport.Height));
    }

    /// <summary>Pruebas: lanza la petición de una tesela concreta.</summary>
    internal void RequestTileForTest(int zoom, int x, int y) => RequestTile(zoom, x, y);

    /// <summary>Pruebas: la petición de una tesela sigue viva o se ha cancelado.</summary>
    internal bool IsTileRequestCancelledForTest(int zoom, int x, int y) =>
        _tiles.TryGetValue(TileKey(zoom, x, y), out TileEntry? entry)
        && entry.Cancellation?.IsCancellationRequested == true;

    /// <summary>Pruebas: hay una tesela decodificada en memoria.</summary>
    internal bool HasTileForTest(int zoom, int x, int y) =>
        _tiles.TryGetValue(TileKey(zoom, x, y), out TileEntry? entry) && entry.Bitmap is not null;

    /// <summary>Pruebas: bytes que ocupan ahora las teselas en memoria.</summary>
    internal long TileBytesForTest => _tiles.Values.Sum(entry => entry.Bytes);

    /// <summary>Pruebas: número de entradas de tesela, con o sin imagen.</summary>
    internal int TileCountForTest => _tiles.Count;

    /// <summary>Pruebas: fija las teselas que el desalojo no puede tocar.</summary>
    internal void SetVisibleTilesForTest(params (int Zoom, int X, int Y)[] tiles)
    {
        _visibleTileKeys.Clear();
        foreach ((int zoom, int x, int y) in tiles)
            _visibleTileKeys.Add(TileKey(zoom, x, y));
    }

    /// <summary>Pruebas: teselas visibles del nivel pedido, sin el anillo exterior.</summary>
    internal (int X, int Y)[] VisibleTilesForTest(int zoom) =>
        ComputeVisibleTiles(zoom, Viewport, new Rect(0, 0, Viewport.Width, Viewport.Height))
            .Select(tile => (tile.X, tile.Y))
            .ToArray();

    /// <summary>Pruebas: existe una entrada de tesela, tenga imagen o no.</summary>
    internal bool TileEntryExistsForTest(int zoom, int x, int y) =>
        _tiles.ContainsKey(TileKey(zoom, x, y));

    /// <summary>Pruebas: la petición de una tesela sigue en curso.</summary>
    internal bool IsTileRequestPendingForTest(int zoom, int x, int y) =>
        _tiles.TryGetValue(TileKey(zoom, x, y), out TileEntry? entry) && entry.Requesting;

    /// <summary>Pruebas: peticiones de tesela en curso.</summary>
    internal int PendingTileRequestCountForTest =>
        _tiles.Values.Count(entry => entry.Requesting);

    /// <summary>Pruebas: cancela la petición de una tesela concreta.</summary>
    internal void CancelTileRequestForTest(int zoom, int x, int y)
    {
        if (_tiles.TryGetValue(TileKey(zoom, x, y), out TileEntry? entry))
            entry.Cancellation?.Cancel();
    }

    /// <summary>Pruebas: ejecuta el vencimiento del plazo como el temporizador real.</summary>
    internal void LevelSwapDeadlineForTest()
    {
        CompletePendingLevelSwap();
        InvalidateVisual();
    }

    internal static int MaxRetainedOffscreenRequestsForTest => MaxRetainedOffscreenRequests;

    internal static int MaxRememberedTileFailuresForTest => MaxRememberedTileFailures;

    /// <summary>Marca el grupo elegido y el punto de la foto elegida.</summary>
    public void SetSelection(long? clusterId, long? photoId, double? photoLat = null, double? photoLon = null)
    {
        _selectedClusterId = clusterId;
        _selectedPhotoLat = photoLat;
        _selectedPhotoLon = photoLon;
        foreach (MapMarker marker in _markers.Values)
            marker.IsSelected = clusterId is long id && marker.Cluster.ClusterId == id;
        InvalidateVisual();
    }

    /// <summary>Pasa el foco al mapa.</summary>
    public void FocusMap() => Focus();

    /// <inheritdoc />
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Viewport.Resize(sizeInfo.NewSize.Width, sizeInfo.NewSize.Height);
        AfterViewChanged(settle: false);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Brush("Argos.Brush.Sunken", Color.FromRgb(0x12, 0x0F, 0x0C)), null, area);

        if (Index is not null && area.Width > 0 && area.Height > 0)
        {
            SyncZoomLevel();
            UpdateMarkerPositions();
            DrawTiles(dc, area);
            dc.DrawRectangle(Brush("Argos.Brush.Map.Veil", Color.FromArgb(0x14, 0xE5, 0xA2, 0x4A)), null, area);
            DrawMarkers(dc);
            DrawSelectedPoint(dc);
        }
    }

    // ------------------------------------------------------------------ Capas

    private void DrawTiles(DrawingContext dc, Rect area)
    {
        if (Tiles is null)
            return;

        // El nivel se redondea hacia arriba: reducir la tesela del nivel siguiente se ve más nítido
        // que ampliar la del anterior. Por encima de Tiles.MaxZoom se pide al almacén de detalle;
        // si no hay, se amplía la tesela del último zoom con datos (TryDrawTile).
        int maxZoom = DetailTiles?.MaxZoom ?? Tiles.MaxZoom;
        int zoom = TileZoomOf(Viewport.Zoom, maxZoom);
        bool detailZoom = zoom > Tiles.MaxZoom && DetailTiles is not null;
        int baseZoom = Tiles.MaxZoom;
        List<VisibleTile> visible = ComputeVisibleTiles(zoom, Viewport, area);

        // Cambio de nivel: no se mezclan teselas exactas sueltas del nivel nuevo. Se sigue pintando
        // el padre o las hijas que ya se veían hasta que estén todas las visibles en memoria o hasta
        // que venza el plazo; entonces se pintan todas a la vez. Al moverse dentro del mismo nivel,
        // las que llegan se pintan solas.
        bool allowExact = zoom == _committedTileZoom;
        if (_committedTileZoom < 0)
        {
            _committedTileZoom = zoom;
            allowExact = true;
        }
        else if (zoom != _committedTileZoom && zoom != _pendingTileZoom)
        {
            _pendingTileZoom = zoom;
            _levelSwapStarted = Clock();
            StartLevelSwapTimer();
        }
        else if (zoom == _committedTileZoom && _pendingTileZoom >= 0)
        {
            _pendingTileZoom = -1;
            StopLevelSwapTimer();
        }

        if (_pendingTileZoom == zoom)
        {
            bool allInMemory = AllVisibleTilesInMemory(visible, zoom);
            bool timedOut = Clock() - _levelSwapStarted >= TimeSpan.FromMilliseconds(LevelSwapTimeoutMilliseconds);
            if (allInMemory || timedOut)
            {
                _committedTileZoom = zoom;
                _pendingTileZoom = -1;
                allowExact = true;
                StopLevelSwapTimer();
            }
        }

        _visibleTileKeys.Clear();
        int requests = 0;
        foreach (VisibleTile tile in visible)
        {
            string key = TileKey(zoom, tile.X, tile.Y);
            _visibleTileKeys.Add(key);
            // El padre Canvas de respaldo también sigue siendo necesario: si no, la limpieza de
            // peticiones cancelaría la que se pide al fallar la tesela de detalle.
            if (detailZoom)
                _visibleTileKeys.Add(BaseParentKey(zoom, tile.X, tile.Y, baseZoom));

            bool exact = TryDrawTile(dc, zoom, tile.X, tile.Y, tile.Rect, allowExact, out bool drawn);
            if (drawn && !_hasTiles)
            {
                _hasTiles = true;
                // Fuera del pintado: quien escucha quita la nota «Natural Earth».
                Dispatcher.BeginInvoke(() => TilesStateChanged?.Invoke(this, EventArgs.Empty));
            }
            // Una tesela de un zoom menor solo tapa el hueco: la del zoom actual se pide igual.
            if (!exact && requests < MaxTileRequestsPerFrame)
            {
                RequestTile(zoom, tile.X, tile.Y);
                requests++;
            }
        }

        CancelRequestsOutside(_visibleTileKeys, zoom);
    }

    // Enumera las teselas que tocan la vista con un anillo de una tesela alrededor, de centro hacia
    // fuera: lo primero que se pide es lo que está debajo del puntero y lo último, las esquinas.
    private static List<VisibleTile> ComputeVisibleTiles(int zoom, MapViewport view, Rect area,
        bool includeOutsideRing = false)
    {
        int count = 1 << zoom;
        double scale = view.Scale;
        (double centerX, double centerY) = WebMercator.ToWorld(view.CenterLat, view.CenterLon);
        int firstX = (int)Math.Floor(centerX * count - (view.Width / 2) / scale * count) - 1;
        int lastX = (int)Math.Floor(centerX * count + (view.Width / 2) / scale * count) + 1;
        int firstY = (int)Math.Floor(centerY * count - (view.Height / 2) / scale * count) - 1;
        int lastY = (int)Math.Floor(centerY * count + (view.Height / 2) / scale * count) + 1;

        var tiles = new List<VisibleTile>();
        for (int ty = firstY; ty <= lastY; ty++)
        {
            if (ty < 0 || ty >= count)
                continue;
            for (int tx = firstX; tx <= lastX; tx++)
            {
                if (tx < 0 || tx >= count)
                    continue;

                double left = view.Width / 2 + (tx / (double)count - centerX) * scale;
                double top = view.Height / 2 + (ty / (double)count - centerY) * scale;
                var rect = new Rect(left, top, scale / count, scale / count);
                if (!includeOutsideRing && !rect.IntersectsWith(area))
                    continue;

                tiles.Add(new VisibleTile(tx, ty, rect));
            }
        }

        tiles.Sort((left, right) => DistanceSquared(left.Rect, view).CompareTo(DistanceSquared(right.Rect, view)));
        return tiles;
    }

    private static double DistanceSquared(Rect rect, MapViewport view)
    {
        double dx = rect.X + rect.Width / 2 - view.Width / 2;
        double dy = rect.Y + rect.Height / 2 - view.Height / 2;
        return dx * dx + dy * dy;
    }

    private bool AllVisibleTilesInMemory(List<VisibleTile> visible, int zoom)
    {
        foreach (VisibleTile tile in visible)
        {
            if (!_tiles.TryGetValue(TileKey(zoom, tile.X, tile.Y), out TileEntry? entry)
                || entry.Bitmap is null)
            {
                return false;
            }
        }

        return true;
    }

    private static int TileZoomOf(double zoom, int maxZoom) =>
        Math.Clamp((int)Math.Ceiling(zoom - TileLevelEpsilon), 0, maxZoom);

    // Pinta la tesela exacta si está y, debajo, lo mejor disponible: el padre ampliado y las hijas
    // del zoom siguiente que ya estaban en pantalla (las que se veían antes de alejar). Devuelve si
    // la del zoom pedido está en memoria; drawn dice si pintó alguna.
    private bool TryDrawTile(DrawingContext dc, int zoom, int x, int y, Rect rect, bool allowExact, out bool drawn)
    {
        drawn = false;
        var exactDestination = new Rect(rect.X, rect.Y, rect.Width + TileOverlap, rect.Height + TileOverlap);
        TileEntry? exactEntry = null;
        bool exact = _tiles.TryGetValue(TileKey(zoom, x, y), out exactEntry) && exactEntry.Bitmap is not null;
        if (exact && allowExact)
        {
            DrawTile(dc, exactEntry!, exactDestination, rect, ref drawn);
            ExactTileDrawnForTest?.Invoke(zoom, x, y);
            return true;
        }

        // Los padres, de más lejano a más cercano, tapan el fondo mientras la exacta falta.
        for (int level = 0; level < zoom; level++)
        {
            int shift = zoom - level;
            int px = shift >= 31 ? 0 : x >> shift;
            int py = shift >= 31 ? 0 : y >> shift;
            if (!_tiles.TryGetValue(TileKey(level, px, py), out TileEntry? parent) || parent.Bitmap is null)
                continue;

            double size = 256 * Math.Pow(2, Viewport.Zoom - level);
            (double centerX, double centerY) = WebMercator.ToWorld(Viewport.CenterLat, Viewport.CenterLon);
            int levelCount = 1 << level;
            double left = Viewport.Width / 2 + (px / (double)levelCount - centerX) * Viewport.Scale;
            double top = Viewport.Height / 2 + (py / (double)levelCount - centerY) * Viewport.Scale;
            // Un píxel de más a la derecha y abajo: la tesela siguiente lo tapa y no queda la línea
            // del suavizado en la junta.
            DrawTile(dc, parent, new Rect(left, top, size + TileOverlap, size + TileOverlap), rect, ref drawn);
        }

        // Al alejar, las cuatro hijas del zoom siguiente ya eran las que se veían: se pintan encima
        // del padre para no enseñar los cuadrados del nivel nuevo mientras llega su tesela.
        int maxZoom = DetailTiles?.MaxZoom ?? Tiles?.MaxZoom ?? (int)MapViewport.ZoomMax;
        if (zoom < maxZoom)
        {
            double halfWidth = rect.Width / 2;
            double halfHeight = rect.Height / 2;
            for (int iy = 0; iy <= 1; iy++)
            {
                for (int ix = 0; ix <= 1; ix++)
                {
                    if (!_tiles.TryGetValue(TileKey(zoom + 1, x * 2 + ix, y * 2 + iy), out TileEntry? child)
                        || child.Bitmap is null)
                    {
                        continue;
                    }

                    var quarter = new Rect(rect.X + halfWidth * ix, rect.Y + halfHeight * iy, halfWidth, halfHeight);
                    DrawTile(dc, child,
                        new Rect(quarter.X, quarter.Y, quarter.Width + TileOverlap, quarter.Height + TileOverlap),
                        quarter, ref drawn);
                }
            }
        }

        // Si el nivel nuevo aún no se puede mezclar pero debajo no hay nada que enseñar, se pinta
        // la exacta como último recurso: mejor una tesela suelta que un cuadrado vacío.
        if (exact && !drawn)
        {
            DrawTile(dc, exactEntry!, exactDestination, rect, ref drawn);
            ExactTileDrawnForTest?.Invoke(zoom, x, y);
        }

        return exact;
    }

    private void DrawTile(DrawingContext dc, TileEntry entry, Rect destination, Rect clipSource, ref bool drawn)
    {
        BitmapSource? bitmap = entry.Bitmap;
        if (bitmap is null)
            return;

        entry.LastUsed = Clock();
        TileDrawnForTest?.Invoke(destination);
        var clip = new Rect(clipSource.X, clipSource.Y,
            clipSource.Width + TileOverlap, clipSource.Height + TileOverlap);
        dc.PushClip(new RectangleGeometry(clip));
        dc.DrawImage(bitmap, destination);
        if (entry.Labels is not null)
            dc.DrawImage(entry.Labels, destination);
        dc.Pop();
        drawn = true;
    }

    private void InvalidateLater() => StartRendering();

    private bool HasRunningAnimations()
    {
        DateTime now = Clock();
        return _visibleMarkers.Any(marker => marker.BornAt != DateTime.MinValue
            && (now - marker.BornAt).TotalMilliseconds < _markerFade.TotalMilliseconds);
    }

    private bool HasRunningVisualAnimations() => HasRunningAnimations()
        || _visibleMarkers.Any(marker => marker.Scale is > 1.001 or < 0.999);

    // Las peticiones de los niveles contiguos que salen de vista se dejan terminar para que queden
    // en caché; las de niveles más lejanos se cancelan. Mientras dura un zoom de rueda se protege
    // además todo el camino hasta el nivel de destino. De las conservadas solo se retienen unas
    // pocas: en un arrastre largo no deben acumularse por delante de las visibles nuevas.
    private void CancelRequestsOutside(HashSet<string> needed, int currentZoom)
    {
        var retained = new List<(string Key, TileEntry Entry)>();
        int maxZoom = DetailTiles?.MaxZoom ?? Tiles?.MaxZoom ?? (int)MapViewport.ZoomMax;
        int targetZoom = _zoomAnimating ? TileZoomOf(_targetZoom, maxZoom) : -1;
        int targetLow = targetZoom < 0 ? 0 : Math.Min(currentZoom, targetZoom);
        int targetHigh = targetZoom < 0 ? -1 : Math.Max(currentZoom, targetZoom);

        foreach ((string key, TileEntry entry) in _tiles)
        {
            if (!entry.Requesting || needed.Contains(key))
                continue;

            bool targetProtected = targetZoom >= 0 && entry.Zoom >= targetLow && entry.Zoom <= targetHigh;
            bool adjacent = Math.Abs(entry.Zoom - currentZoom) <= 1;
            if (!adjacent && !targetProtected)
            {
                entry.Cancellation?.Cancel();
                continue;
            }

            if (!targetProtected)
                retained.Add((key, entry));
        }

        if (retained.Count <= MaxRetainedOffscreenRequests)
            return;

        foreach ((string _, TileEntry entry) in retained
            .OrderBy(item => item.Entry.LastUsed)
            .Take(retained.Count - MaxRetainedOffscreenRequests))
        {
            entry.Cancellation?.Cancel();
        }
    }

    private void CancelAllTileRequests()
    {
        foreach (TileEntry entry in _tiles.Values)
        {
            entry.Cancellation?.Cancel();
            entry.Cancellation?.Dispose();
            entry.Cancellation = null;
            entry.Requesting = false;
        }

        _tiles.Clear();
        _visibleTileKeys.Clear();
        _preloadQueue.Clear();
        _committedTileZoom = -1;
        _pendingTileZoom = -1;
        _quiet = false;
        StopLevelSwapTimer();
    }

    // Pide el padre Canvas del último zoom con datos que contiene una tesela de detalle; se pinta
    // ampliado mientras el detalle falta o mientras no vuelve a intentarse.
    private void RequestBaseParent(int zoom, int x, int y)
    {
        if (Tiles is not { } tiles || zoom <= tiles.MaxZoom)
            return;

        int shift = zoom - tiles.MaxZoom;
        RequestTile(tiles.MaxZoom, x >> shift, y >> shift);
    }

    private bool RequestTile(int zoom, int x, int y)
    {
        if (Tiles is null)
            return false;

        string key = TileKey(zoom, x, y);
        if (_tiles.TryGetValue(key, out TileEntry? existing))
        {
            if (existing.Requesting || existing.Bitmap is not null)
                return false;
            if (existing.Failed
                && existing.FailedAt is DateTime failed
                && (Clock() - failed).TotalSeconds < TileFailureRetrySeconds)
            {
                return false;
            }

            existing.Failed = false;
            existing.FailedAt = null;
        }

        var entry = existing ?? new TileEntry();
        entry.Zoom = zoom;
        entry.Requesting = true;
        entry.LastUsed = Clock();
        entry.Cancellation?.Dispose();
        entry.Cancellation = new CancellationTokenSource();
        CancellationToken token = entry.Cancellation.Token;
        _tiles[key] = entry;
        TileRequestedForTest?.Invoke(zoom, x, y);
        bool hiDpi = HiDpi;
        bool detail = zoom > Tiles.MaxZoom && DetailTiles is not null;
        TileStore store = detail ? DetailTiles! : Tiles;
        // El detalle lleva los nombres dentro: por encima del zoom base no hay capa de etiquetas.
        TileStore? labelStore = detail ? null : LabelTiles;
        _ = Task.Run(async () =>
        {
            byte[]? png = null;
            byte[]? labelPng = null;
            bool cancelled = false;
            try
            {
                // Base y nombres a la vez: en serie eran dos viajes de 65-175 ms por tesela.
                Task<byte[]?> tileTask = store.GetAsync(zoom, x, y, hiDpi, token);
                Task<byte[]?> labelTask = labelStore is null
                    ? Task.FromResult<byte[]?>(null)
                    : labelStore.GetAsync(zoom, x, y, hiDpi, token);
                png = await AllowUncachedAsync(tileTask).ConfigureAwait(false);
                labelPng = await AllowUncachedAsync(labelTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            if (cancelled)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    entry.Requesting = false;
                    entry.Cancellation?.Dispose();
                    entry.Cancellation = null;
                    PurgeStaleTileEntries();
                });
                return;
            }

            // El recoloreado va en el hilo de trabajo, antes de tocar el despachador.
            BitmapSource? bitmap = png is null ? null : Decode(png, store.Recolor);
            BitmapSource? labels = labelPng is null ? null : Decode(labelPng, TileRecolor.None);
            await Dispatcher.InvokeAsync(() =>
            {
                entry.Requesting = false;
                entry.Cancellation?.Dispose();
                entry.Cancellation = null;
                if (bitmap is null)
                {
                    entry.Failed = true;
                    entry.FailedAt = Clock();
                    // Sin tesela de detalle (error o aviso descartado por TileStore), se pide el
                    // padre Canvas del último zoom con datos para que el hueco no quede en blanco.
                    if (detail)
                        RequestBaseParent(zoom, x, y);
                    PurgeStaleTileEntries();
                }
                else
                {
                    entry.Bitmap = bitmap;
                    entry.Labels = labels;
                    entry.Bytes = BitmapBytes(bitmap) + (labels is null ? 0 : BitmapBytes(labels));
                    entry.Failed = false;
                    entry.FailedAt = null;
                    TrimTiles();
                }

                PumpPreload();
                TilesStateChanged?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
            });
        });
        return true;
    }

    // Si la caché no se puede escribir, la tesela descargada se pinta igualmente: el fallo se
    // comunica a la precarga, que se detiene, pero el mapa no deja el hueco en blanco.
    private static async Task<byte[]?> AllowUncachedAsync(Task<byte[]?> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (TileCacheWriteException ex)
        {
            Trace.TraceWarning($"No puedo guardar la tesela del mapa: {ex.Message}");
            return ex.Content;
        }
    }

    // El presupuesto se mide en bytes decodificados, no en número de teselas: una BGRA de 256x256
    // ocupa 256 KB y una hiDpi el cuádruple. Se desaloja por último uso y nunca lo visible.
    private void TrimTiles()
    {
        long total = 0;
        foreach (TileEntry entry in _tiles.Values)
            total += entry.Bytes;
        if (total <= _tileMemoryBudgetBytes)
            return;

        foreach ((string key, TileEntry entry) in _tiles.OrderBy(pair => pair.Value.LastUsed).ToArray())
        {
            if (total <= _tileMemoryBudgetBytes)
                break;
            if (entry.Requesting || entry.Bytes == 0 || _visibleTileKeys.Contains(key))
                continue;

            total -= entry.Bytes;
            entry.Cancellation?.Dispose();
            _tiles.Remove(key);
        }

        PurgeStaleTileEntries();
    }

    // Las entradas sin imagen que ya no se piden no se quedan para siempre: las canceladas se
    // borran y de los fallos recientes se conservan como mucho MaxRememberedTileFailures para
    // respetar el enfriamiento de 60 s sin que el diccionario crezca durante toda la sesión.
    private void PurgeStaleTileEntries()
    {
        var stale = new List<string>();
        var recentFailures = new List<(string Key, TileEntry Entry)>();
        foreach ((string key, TileEntry entry) in _tiles)
        {
            if (entry.Bitmap is not null || entry.Requesting || _visibleTileKeys.Contains(key))
                continue;

            bool recentFailure = entry.Failed
                && entry.FailedAt is DateTime failed
                && (Clock() - failed).TotalSeconds < TileFailureRetrySeconds;
            if (recentFailure)
                recentFailures.Add((key, entry));
            else
                stale.Add(key);
        }

        if (recentFailures.Count > MaxRememberedTileFailures)
        {
            foreach ((string key, _) in recentFailures
                .OrderByDescending(item => item.Entry.FailedAt)
                .Skip(MaxRememberedTileFailures))
            {
                stale.Add(key);
            }
        }

        foreach (string key in stale)
        {
            if (_tiles.Remove(key, out TileEntry? entry))
                entry.Cancellation?.Dispose();
        }
    }

    private static long BitmapBytes(BitmapSource bitmap) =>
        (long)bitmap.PixelWidth * bitmap.PixelHeight * ((bitmap.Format.BitsPerPixel + 7) / 8);

    private void StartLevelSwapTimer()
    {
        StopLevelSwapTimer();
        // Con el reloj detenido (pruebas) el plazo se comprueba al volver a pintar; este aviso
        // garantiza que el fotograma del vencimiento llegue también con el reloj real.
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(LevelSwapTimeoutMilliseconds),
        };
        timer.Tick += (_, _) =>
        {
            // Un tick de un temporizador ya sustituido no debe confirmar el nivel nuevo.
            if (!ReferenceEquals(_levelSwapTimer, timer))
                return;
            // El temporizador puede saltar unos milisegundos antes de que Clock() alcance el plazo:
            // se confirma el cambio sin condiciones para que el repintado no se quede esperando.
            CompletePendingLevelSwap();
            InvalidateVisual();
        };
        _levelSwapTimer = timer;
        timer.Start();
    }

    private void CompletePendingLevelSwap()
    {
        if (_pendingTileZoom < 0)
            return;

        _committedTileZoom = _pendingTileZoom;
        _pendingTileZoom = -1;
        StopLevelSwapTimer();
    }

    private void StopLevelSwapTimer()
    {
        _levelSwapTimer?.Stop();
        _levelSwapTimer = null;
    }

    private void DrawMarkers(DrawingContext dc)
    {
        if (_visibleMarkers.Count == 0)
            return;

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (MapMarker marker in _visibleMarkers)
        {
            marker.Screen = Viewport.ScreenOf(marker.Cluster.Lat, marker.Cluster.Lon);
            DrawMarker(dc, marker, pixelsPerDip);
        }
    }

    private void DrawMarker(DrawingContext dc, MapMarker marker, double pixelsPerDip)
    {
        // Un marcador de nivel nuevo espera a su miniatura: sin ella no se pinta el marco vacío.
        if (!IsMarkerPaintable(marker))
            return;

        double opacity = marker.Opacity;
        if (marker.BornAt != DateTime.MinValue)
        {
            double elapsed = (Clock() - marker.BornAt).TotalMilliseconds;
            opacity = Math.Clamp(elapsed / _markerFade.TotalMilliseconds, 0, 1);
            marker.Opacity = opacity;
            if (opacity < 1)
                InvalidateLater();
        }

        if (opacity <= 0)
            return;

        // Posición en píxeles de dispositivo: la miniatura no se remuestrea distinto al arrastrar.
        Point screen = SnapToDevicePixels(marker.Screen);
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(screen.X, screen.Y));
        dc.PushTransform(new ScaleTransform(marker.Scale, marker.Scale));

        double half = _markerSize / 2;
        var box = new Rect(-half, -half, _markerSize, _markerSize);
        double shadow = marker.IsHovered ? _shadowOpacityHover : _shadowOpacity;
        dc.DrawRoundedRectangle(ShadowBrush(shadow), null,
            new Rect(-half + 1, -half + 4, _markerSize - 2, _markerSize - 2), 8, 8);
        dc.DrawRoundedRectangle(null, Pen("Argos.Brush.Map.Halo", Color.FromArgb(0x73, 0, 0, 0), 1),
            new Rect(-half - 0.5, -half - 0.5, _markerSize + 1, _markerSize + 1), 9, 9);
        dc.DrawRoundedRectangle(Brush("Argos.Brush.Map.Paper", Color.FromRgb(0xF2, 0xED, 0xE4)), null, box, 8, 8);

        double photoSize = _markerSize - _markerFrame * 2;
        var photo = new Rect(-photoSize / 2, -photoSize / 2, photoSize, photoSize);
        if (marker.Photo is not null)
        {
            dc.PushClip(new RectangleGeometry(photo, 4, 4));
            dc.DrawImage(marker.Photo, photo);
            dc.Pop();
        }
        else
        {
            dc.DrawRoundedRectangle(Brush("Argos.Brush.Map.Slot", Color.FromRgb(0x2E, 0x28, 0x20)), null, photo, 4, 4);
            if (marker.PhotoFailed)
            {
                FormattedText glyph = PictureGlyph(pixelsPerDip);
                dc.DrawText(glyph, new Point(-glyph.Width / 2, -glyph.Height / 2));
            }
        }

        if (marker.Count >= 2)
        {
            FormattedText text = CountText(marker.CountText, pixelsPerDip);
            double width = Math.Max(_badgeHeight, text.Width + 12);
            double badgeRight = half + _badgeOffset;
            var badge = new Rect(badgeRight - width, -badgeRight, width, _badgeHeight);
            dc.DrawRoundedRectangle(Brush("Argos.Brush.Map.BadgeFill", Color.FromRgb(0x21, 0x1C, 0x15)), null,
                badge, 4, 4);
            dc.DrawRoundedRectangle(null,
                Pen("Argos.Brush.Map.Paper", Color.FromRgb(0xF2, 0xED, 0xE4), _ringWidth), badge, 4, 4);
            dc.DrawText(text, new Point(badge.X + (badge.Width - text.Width) / 2,
                badge.Y + (badge.Height - text.Height) / 2));
        }

        dc.Pop();
        dc.Pop();

        if (marker.IsSelected)
        {
            dc.PushOpacity(opacity);
            dc.PushTransform(new TranslateTransform(screen.X, screen.Y));
            double outer = half + _ringGap + _ringWidth;
            dc.DrawRoundedRectangle(null,
                Pen("Argos.Brush.Accent", Color.FromRgb(0xE5, 0xA2, 0x4A), _ringWidth),
                new Rect(-outer, -outer, outer * 2, outer * 2), 12, 12);
            dc.Pop();
            dc.Pop();
        }

        if (marker.IsFocused)
        {
            dc.PushOpacity(opacity);
            dc.PushTransform(new TranslateTransform(screen.X, screen.Y));
            double outer = half + _focusOffset;
            dc.DrawRoundedRectangle(null, Pen("Argos.Brush.FocusOuter", Colors.White, _ringWidth),
                new Rect(-outer, -outer, outer * 2, outer * 2), 16, 16);
            dc.DrawRoundedRectangle(null, Pen("Argos.Brush.FocusInner", Colors.Black, 1),
                new Rect(-outer + 1, -outer + 1, (outer - 1) * 2, (outer - 1) * 2), 15, 15);
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawSelectedPoint(DrawingContext dc)
    {
        if (_selectedPhotoLat is not double lat || _selectedPhotoLon is not double lon)
            return;

        Point point = Viewport.ScreenOf(lat, lon);
        if (double.IsNaN(point.X) || point.X < -20 || point.Y < -20
            || point.X > ActualWidth + 20 || point.Y > ActualHeight + 20)
        {
            return;
        }

        double radius = _dotSize / 2;
        dc.DrawEllipse(null, Pen("Argos.Brush.Map.Halo", Color.FromArgb(0x73, 0, 0, 0), 1),
            point, radius + 3, radius + 3);
        dc.DrawEllipse(Brush("Argos.Brush.Accent", Color.FromRgb(0xE5, 0xA2, 0x4A)),
            Pen("Argos.Brush.Map.Paper", Color.FromRgb(0xF2, 0xED, 0xE4), _ringWidth), point, radius, radius);
    }

    private Brush Brush(string key, Color fallback)
    {
        if (_brushes.TryGetValue(key, out Brush? cached))
            return cached;

        Brush brush = TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
        if (brush.CanFreeze)
            brush.Freeze();
        _brushes[key] = brush;
        return brush;
    }

    private Pen Pen(string key, Color fallback, double thickness)
    {
        var cacheKey = (key, thickness);
        if (_pens.TryGetValue(cacheKey, out Pen? cached))
            return cached;

        var pen = new Pen(Brush(key, fallback), thickness);
        if (pen.CanFreeze)
            pen.Freeze();
        _pens[cacheKey] = pen;
        return pen;
    }

    private Brush ShadowBrush(double opacity)
    {
        byte alpha = (byte)Math.Clamp(opacity * 255, 0, 255);
        string key = $"shadow:{alpha}";
        if (_brushes.TryGetValue(key, out Brush? cached))
            return cached;

        var brush = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        brush.Freeze();
        _brushes[key] = brush;
        return brush;
    }

    private FormattedText CountText(string text, double pixelsPerDip)
    {
        int dip = (int)Math.Round(pixelsPerDip * 100);
        var key = (text, dip);
        if (_countTexts.TryGetValue(key, out FormattedText? cached))
            return cached;

        if (_countTexts.Count >= MaxCachedCountTexts)
            _countTexts.Clear();

        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Variable Small"), 12,
            Brush("Argos.Brush.Map.BadgeText", Color.FromRgb(0xF2, 0xED, 0xE4)), pixelsPerDip);
        _countTexts[key] = formatted;
        return formatted;
    }

    private FormattedText PictureGlyph(double pixelsPerDip)
    {
        int dip = (int)Math.Round(pixelsPerDip * 100);
        var key = ("picture", dip);
        if (_countTexts.TryGetValue(key, out FormattedText? cached))
            return cached;

        var glyph = new FormattedText("\uE8B9", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe Fluent Icons"), 20,
            Brush("Argos.Brush.TextTertiary", Color.FromRgb(0x9C, 0x94, 0x88)), pixelsPerDip);
        _countTexts[key] = glyph;
        return glyph;
    }

    private bool HiDpi => VisualTreeHelper.GetDpi(this).DpiScaleX >= 1.5;

    private Point SnapToDevicePixels(Point point)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        return new Point(
            Math.Round(point.X * dpi.DpiScaleX) / dpi.DpiScaleX,
            Math.Round(point.Y * dpi.DpiScaleY) / dpi.DpiScaleY);
    }

    private void LoadTokens()
    {
        _markerSize = DoubleToken("Argos.Map.MarkerSize", MapMarker.Size);
        _markerFrame = DoubleToken("Argos.Map.MarkerFrame", 4);
        _badgeHeight = DoubleToken("Argos.Map.BadgeHeight", 24);
        _badgeOffset = DoubleToken("Argos.Map.BadgeOffset", 8);
        _ringGap = DoubleToken("Argos.Map.RingGap", 2);
        _ringWidth = DoubleToken("Argos.Map.RingWidth", 2);
        _focusOffset = DoubleToken("Argos.Map.FocusOffset", 8);
        _hoverScale = DoubleToken("Argos.Map.HoverScale", 1.06);
        _dotSize = DoubleToken("Argos.Map.DotSize", 12);
        _shadowOpacity = DoubleToken("Argos.Map.ShadowOpacity", IsDark ? 0.55 : 0.30);
        _shadowOpacityHover = DoubleToken("Argos.Map.ShadowOpacityHover", IsDark ? 0.80 : 0.45);
        _markerFade = DurationToken("Argos.Duration.Fast", TimeSpan.FromMilliseconds(167));
        _brushes.Clear();
        _pens.Clear();
        _countTexts.Clear();
    }

    private double DoubleToken(string key, double fallback) =>
        TryFindResource(key) is double value ? value : fallback;

    private TimeSpan DurationToken(string key, TimeSpan fallback) =>
        TryFindResource(key) is Duration value ? value.TimeSpan : fallback;

    private static string TileKey(int z, int x, int y) => $"{z}/{x}/{y}";

    // Clave del padre Canvas que contiene una tesela de detalle.
    private static string BaseParentKey(int zoom, int x, int y, int baseZoom) =>
        TileKey(baseZoom, x >> (zoom - baseZoom), y >> (zoom - baseZoom));

    internal static BitmapSource? Decode(byte[] bytes, TileRecolor recolor)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new System.IO.MemoryStream(bytes, writable: false);
            image.EndInit();
            image.Freeze();
            return recolor == TileRecolor.None ? image : Recolor(image, recolor);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    // Convierte a BGRA, aplica la curva y congela el resultado para pasarlo al hilo de interfaz.
    private static BitmapSource Recolor(BitmapSource image, TileRecolor recolor)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        byte[] pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        TileRecolorizer.Apply(pixels, recolor);
        BitmapSource result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight,
            converted.DpiX, converted.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    // ------------------------------------------------------------------ Marcadores

    private void SyncZoomLevel()
    {
        if (Index is null)
            return;

        int rounded = (int)Math.Round(Viewport.Zoom);
        if (_clusterZoom < 0)
        {
            _clusterZoom = rounded;
            RebuildMarkers();
            return;
        }

        bool changed = false;
        while (rounded > _clusterZoom && Viewport.Zoom >= _clusterZoom + 0.5 + ClusterHysteresis)
        {
            _clusterZoom++;
            changed = true;
        }

        while (rounded < _clusterZoom && Viewport.Zoom < _clusterZoom - 0.5 - ClusterHysteresis)
        {
            _clusterZoom--;
            changed = true;
        }

        if (changed)
        {
            RebuildMarkers(fadeIn: true);
            ClusterLevelChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Al desplazar o volar al mismo zoom también cambian los grupos de la zona: se reconstruyen
    /// como mucho cada 100 ms durante el gesto (el settle los deja exactos).
    /// </summary>
    private void MaybeRefreshMarkersDuringGesture()
    {
        if (_clusterZoom < 0)
            return;

        DateTime now = Clock();
        if ((now - _lastMarkerRefresh).TotalMilliseconds < MarkerRefreshMilliseconds)
            return;

        RebuildMarkers();
    }

    private void RebuildMarkers(bool fadeIn = false)
    {
        if (Index is null)
            return;

        _lastMarkerRefresh = Clock();
        (double west, double south, double east, double north) = BoundsWithMargin();
        IReadOnlyList<GeoCluster> clusters = Index.GetClusters(west, south, east, north, _clusterZoom);
        var keep = new HashSet<long>();
        var next = new List<MapMarker>(Math.Min(clusters.Count, MaxMarkers));

        foreach (GeoCluster cluster in clusters.OrderByDescending(item => item.Count).Take(MaxMarkers))
        {
            keep.Add(cluster.ClusterId);
            if (!_markers.TryGetValue(cluster.ClusterId, out MapMarker? marker))
            {
                marker = new MapMarker(cluster, Viewport.ScreenOf(cluster.Lat, cluster.Lon))
                {
                    EnteringWithFade = fadeIn,
                };
                _markers[cluster.ClusterId] = marker;
                RequestThumbnail(marker);
            }
            else
            {
                marker.IsSelected = _selectedClusterId == cluster.ClusterId;
            }

            next.Add(marker);
        }

        foreach (long id in _markers.Keys.Where(id => !keep.Contains(id)).ToArray())
            _markers.Remove(id);

        next.Sort((left, right) => right.Cluster.Lat.CompareTo(left.Cluster.Lat));
        _visibleMarkers.Clear();
        _visibleMarkers.AddRange(next);
        if (_focused is not null && !_visibleMarkers.Contains(_focused))
            _focused = null;
    }

    private (double West, double South, double East, double North) BoundsWithMargin()
    {
        (double west, double south, double east, double north) = Viewport.Bounds();
        double marginX = 64 / Viewport.Scale * 360;
        double marginY = 64 / Viewport.Scale * 180;
        return (west - marginX, Math.Max(-WebMercator.MaxLat, south - marginY),
            east + marginX, Math.Min(WebMercator.MaxLat, north + marginY));
    }

    private void RequestThumbnail(MapMarker marker)
    {
        long photoId = marker.Cluster.RepresentativePhotoId;
        if (photoId <= 0 || (Thumbs is null && CachedThumbnail is null))
        {
            // Sin forma de cargar la miniatura, el marcador se pinta con el hueco de fallo.
            OnThumbnailFailed(marker);
            return;
        }

        // La caché se consulta primero: la miniatura ya cargada se pinta en el mismo fotograma.
        BitmapSource? cached = Thumbs?.TryGetCached(photoId) ?? CachedThumbnail?.Invoke(photoId);
        if (cached is not null)
        {
            OnThumbnailReady(marker, cached);
            return;
        }

        Thumbs?.Request(photoId,
            bitmap => OnThumbnailReady(marker, bitmap),
            _ => OnThumbnailFailed(marker));
    }

    private void OnThumbnailReady(MapMarker marker, BitmapSource bitmap)
    {
        marker.Photo = bitmap;
        marker.PhotoFailed = false;
        BeginMarkerFade(marker);
        InvalidateVisual();
    }

    private void OnThumbnailFailed(MapMarker marker)
    {
        marker.PhotoFailed = true;
        BeginMarkerFade(marker);
        InvalidateVisual();
    }

    // El fundido de un marcador de nivel nuevo empieza cuando ya se puede pintar (miniatura o fallo).
    private void BeginMarkerFade(MapMarker marker)
    {
        if (!marker.EnteringWithFade || marker.BornAt != DateTime.MinValue)
            return;

        marker.BornAt = Clock();
        marker.Opacity = 0;
        InvalidateLater();
    }

    private static bool IsMarkerPaintable(MapMarker marker) => marker.Photo is not null || marker.PhotoFailed;

    private void UpdateMarkerPositions()
    {
        foreach (MapMarker marker in _markers.Values)
        {
            marker.Screen = Viewport.ScreenOf(marker.Cluster.Lat, marker.Cluster.Lon);
            marker.Scale = marker.IsHovered
                ? Math.Clamp(marker.Scale + (_hoverScale - marker.Scale) * 0.35, 1, _hoverScale)
                : Math.Clamp(marker.Scale + (1 - marker.Scale) * 0.35, 1, _hoverScale);
        }
    }

    private MapMarker? HitTestMarker(Point position)
    {
        for (int index = _visibleMarkers.Count - 1; index >= 0; index--)
        {
            MapMarker marker = _visibleMarkers[index];
            if (IsMarkerPaintable(marker) && marker.HitBox.Contains(position))
                return marker;
        }

        return null;
    }

    // ------------------------------------------------------------------ Movimiento

    private void FlyTo(double lat, double lon, double zoom, int milliseconds)
    {
        CancelSettle();
        _flyAnimating = true;
        _zoomAnimating = false;
        _flyStartLat = Viewport.CenterLat;
        _flyStartLon = Viewport.CenterLon;
        _flyStartZoom = Viewport.Zoom;
        _flyTargetLat = Math.Clamp(lat, -WebMercator.MaxLat, WebMercator.MaxLat);
        _flyTargetLon = lon;
        _flyTargetZoom = Math.Clamp(zoom, Viewport.MinZoom, MapViewport.ZoomMax);
        _flyStarted = TimeSpan.Zero;
        _flyStartPending = true;
        _flyDuration = TimeSpan.FromMilliseconds(milliseconds);
        StartRendering();
    }

    // La animación va con el reloj de composición: WPF puede lanzar Rendering varias veces por
    // fotograma, así que se ignora un instante repetido y todo avanza con el dt real.
    private void StartRendering()
    {
        if (_rendering)
            return;

        _rendering = true;
        _lastRenderingTime = null;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering)
            return;

        _rendering = false;
        _lastRenderingTime = null;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs args)
            AdvanceFrame(args.RenderingTime);
    }

    private void AdvanceFrame(TimeSpan renderingTime)
    {
        if (_lastRenderingTime == renderingTime)
            return;

        double dt = _lastRenderingTime is TimeSpan previous
            ? Math.Clamp((renderingTime - previous).TotalMilliseconds, 0, MaxFrameMilliseconds)
            : 0;
        _lastRenderingTime = renderingTime;
        bool moving = _flyAnimating || _zoomAnimating || _inertia;
        bool active = false;

        if (_flyAnimating)
        {
            if (_flyStartPending)
            {
                _flyStarted = renderingTime;
                _flyStartPending = false;
            }

            double progress = _flyDuration.TotalMilliseconds <= 0
                ? 1
                : Math.Clamp((renderingTime - _flyStarted).TotalMilliseconds / _flyDuration.TotalMilliseconds, 0, 1);
            double eased = 1 - Math.Pow(1 - progress, 3);
            double lonDelta = _flyTargetLon - _flyStartLon;
            if (lonDelta > 180)
                lonDelta -= 360;
            else if (lonDelta < -180)
                lonDelta += 360;

            Viewport.SetView(
                _flyStartLat + (_flyTargetLat - _flyStartLat) * eased,
                _flyStartLon + lonDelta * eased,
                _flyStartZoom + (_flyTargetZoom - _flyStartZoom) * eased);
            active = progress < 1;
            if (!active)
            {
                _flyAnimating = false;
                Viewport.SetView(_flyTargetLat, _flyTargetLon, _flyTargetZoom);
                AfterViewChanged(settle: true);
            }
            else
            {
                AfterViewChanged(settle: false);
            }
        }

        if (_zoomAnimating)
        {
            double difference = _targetZoom - Viewport.Zoom;
            if (Math.Abs(difference) < ZoomStopThreshold)
            {
                Viewport.ZoomAt(_targetZoom, _zoomAnchor);
                _zoomAnimating = false;
                AfterViewChanged(settle: true);
            }
            else
            {
                double factor = 1 - Math.Exp(-dt / ZoomEaseTau);
                Viewport.ZoomAt(Viewport.Zoom + difference * factor, _zoomAnchor);
                active = true;
                AfterViewChanged(settle: false);
            }
        }

        if (_inertia)
        {
            double decay = Math.Exp(-dt / InertiaTau);
            _velocityX *= decay;
            _velocityY *= decay;
            Viewport.PanBy(_velocityX * dt, _velocityY * dt);
            active = true;

            if (Math.Sqrt(_velocityX * _velocityX + _velocityY * _velocityY) < InertiaStop)
            {
                _inertia = false;
                _velocityX = _velocityY = 0;
                AfterViewChanged(settle: true);
            }
            else
            {
                AfterViewChanged(settle: false);
            }
        }

        if (HasRunningVisualAnimations())
            active = true;

        InvalidateVisual();
        if (active)
        {
            // Mientras quede movimiento, el settle de otra animación que acaba no debe caer.
            if (_flyAnimating || _zoomAnimating || _inertia)
                CancelSettle();
            return;
        }

        StopRendering();
        if (moving)
            ScheduleSettle();
    }

    private void AfterViewChanged(bool settle)
    {
        _quiet = false;
        _preloadQueue.Clear();
        SyncZoomLevel();
        UpdateMarkerPositions();
        if (settle)
            RebuildMarkers();
        else
            MaybeRefreshMarkersDuringGesture();
        InvalidateVisual();
        ViewportChanged?.Invoke(this, Viewport);
        if (settle)
            ScheduleSettle();
    }

    private void ScheduleSettle()
    {
        CancelSettle();
        _settleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _settleTimer.Tick += (_, _) => SettleNow();
        _settleTimer.Start();
    }

    private void CancelSettle()
    {
        _settleTimer?.Stop();
        _settleTimer = null;
    }

    private void SettleNow()
    {
        _settleTimer?.Stop();
        _quiet = true;
        RebuildMarkers();
        QueueNeighbourPreload();
        PumpPreload();
        Settled?.Invoke(this, Viewport);
    }

    // Precarga en memoria lo que quepa en el presupuesto: primero el nivel de arriba central,
    // después el de abajo y por último el anillo de una tesela. Se hace de una en una y solo
    // cuando no queda ninguna petición visible pendiente.
    private void QueueNeighbourPreload()
    {
        _preloadQueue.Clear();
        if (Tiles is null)
            return;

        long remaining = _tileMemoryBudgetBytes - _tiles.Values.Sum(entry => entry.Bytes);
        if (remaining <= 0)
            return;

        long perTile = EstimatedPreloadTileBytes();
        int maxZoom = DetailTiles?.MaxZoom ?? Tiles.MaxZoom;
        int zoom = TileZoomOf(Viewport.Zoom, maxZoom);
        var planned = new HashSet<string>(StringComparer.Ordinal);

        AddPreloadLevel(zoom + 1, includeRing: false, planned, ref remaining, perTile);
        AddPreloadLevel(zoom - 1, includeRing: false, planned, ref remaining, perTile);
        AddPreloadLevel(zoom + 1, includeRing: true, planned, ref remaining, perTile);
        AddPreloadLevel(zoom - 1, includeRing: true, planned, ref remaining, perTile);
        AddPreloadLevel(zoom, includeRing: true, planned, ref remaining, perTile);
    }

    private void AddPreloadLevel(int level, bool includeRing, HashSet<string> planned,
        ref long remaining, long estimatedBytes)
    {
        if (Tiles is null)
            return;

        int maxZoom = DetailTiles?.MaxZoom ?? Tiles.MaxZoom;
        if (level < 0 || level > maxZoom)
            return;

        var area = new Rect(0, 0, Viewport.Width, Viewport.Height);
        foreach (VisibleTile tile in ComputeVisibleTiles(level, Viewport, area, includeOutsideRing: includeRing))
        {
            if (remaining < estimatedBytes)
                return;

            string key = TileKey(level, tile.X, tile.Y);
            if (!planned.Add(key))
                continue;
            if (_tiles.TryGetValue(key, out TileEntry? entry))
            {
                if (entry.Bitmap is not null)
                    continue;
                if (entry.Requesting)
                {
                    // Una precarga ya en vuelo también ocupará sitio al decodificarse.
                    remaining -= estimatedBytes;
                    continue;
                }
            }

            _preloadQueue.Enqueue((level, tile.X, tile.Y));
            remaining -= estimatedBytes;
        }
    }

    // Tamaño que ocupará la pareja base+nombres al decodificarse, con el lado real de la tesela
    // (256 px o 512 px en hiDpi) y cuatro bytes por píxel.
    private long EstimatedPreloadTileBytes()
    {
        long side = HiDpi ? 512 : 256;
        long bytes = side * side * 4;
        return LabelTiles is null ? bytes : bytes * 2;
    }

    private void PumpPreload()
    {
        if (!_quiet || HasPendingVisibleRequests())
            return;

        while (_preloadQueue.Count > 0)
        {
            (int level, int x, int y) = _preloadQueue.Dequeue();
            if (RequestTile(level, x, y))
                return;
        }
    }

    private bool HasPendingVisibleRequests()
    {
        foreach (string key in _visibleTileKeys)
        {
            if (_tiles.TryGetValue(key, out TileEntry? entry) && entry.Requesting)
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ Ratón

    /// <inheritdoc />
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton != MouseButton.Left)
            return;

        _settlePendingOnMouseDown = _settleTimer?.IsEnabled == true;
        CancelSettle();
        _dragOrigin = e.GetPosition(this);
        _lastPoint = _dragOrigin;
        _draggedFar = false;
        _dragSamples.Clear();
        _dragSamples.Add((DateTime.UtcNow, _dragOrigin));

        if (_inertia)
        {
            _inertia = false;
            _velocityX = _velocityY = 0;
            _draggedFar = true;
        }

        CaptureMouse();
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = e.GetPosition(this);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            Vector delta = point - _lastPoint;
            if (!_draggedFar && (point - _dragOrigin).Length >= DragThreshold)
                _draggedFar = true;

            if (_draggedFar)
            {
                _markerMode = false;
                Cursor = Cursors.SizeAll;
                Viewport.PanBy(delta.X, delta.Y);
                _lastPoint = point;
                _dragSamples.Add((DateTime.UtcNow, point));
                while (_dragSamples.Count > 8
                    || (_dragSamples.Count > 2 && (DateTime.UtcNow - _dragSamples[0].At).TotalMilliseconds > 100))
                {
                    _dragSamples.RemoveAt(0);
                }

                AfterViewChanged(settle: false);
            }
        }
        else if (!IsMouseCaptured)
        {
            MapMarker? hover = HitTestMarker(point);
            if (!ReferenceEquals(hover, _hovered))
            {
                if (_hovered is not null)
                    _hovered.IsHovered = false;
                _hovered = hover;
                if (_hovered is not null)
                {
                    _hovered.IsHovered = true;
                    ToolTip = DescribeCluster?.Invoke(_hovered.Cluster)
                        ?? (_hovered.IsSinglePhoto ? "1 foto" : $"{_hovered.Count} fotos");
                }
                else
                {
                    ToolTip = null;
                }

                StartRendering();
                InvalidateVisual();
            }

            Cursor = hover is null ? Cursors.Arrow : Cursors.Hand;
        }

        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Left)
            return;

        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;

        if (!_draggedFar)
        {
            bool restoreSettle = _settlePendingOnMouseDown;
            _settlePendingOnMouseDown = false;
            Point point = e.GetPosition(this);
            MapMarker? marker = HitTestMarker(point);
            if (marker is not null)
            {
                ActivateMarker(marker);
            }
            else if (e.ClickCount >= 2)
            {
                (double lat, double lon) = Viewport.CoordinateOf(point.X, point.Y);
                FlyTo(lat, lon, Viewport.Zoom + 1, 200);
            }
            else
            {
                _markerMode = false;
                SelectionCleared?.Invoke(this, EventArgs.Empty);
            }

            // Un clic sin arrastre no mueve la vista: si al bajar el botón había un settle
            // pendiente, debe volver a programarse para que la rejilla acabe de recalcularse.
            if (restoreSettle && !_flyAnimating && !_zoomAnimating && !_inertia)
                ScheduleSettle();
            e.Handled = true;
            return;
        }

        _settlePendingOnMouseDown = false;

        if (_dragSamples.Count >= 2)
        {
            (DateTime firstAt, Point first) = _dragSamples[0];
            (DateTime lastAt, Point last) = _dragSamples[^1];
            double milliseconds = Math.Max(1, (lastAt - firstAt).TotalMilliseconds);
            _velocityX = (last.X - first.X) / milliseconds;
            _velocityY = (last.Y - first.Y) / milliseconds;
            if (Math.Sqrt(_velocityX * _velocityX + _velocityY * _velocityY) >= InertiaStart)
            {
                _inertia = true;
                StartRendering();
            }
            else
            {
                ScheduleSettle();
            }
        }
        else
        {
            ScheduleSettle();
        }

        e.Handled = true;
    }

    private void ActivateMarker(MapMarker marker)
    {
        GeoCluster cluster = marker.Cluster;
        if (cluster.IsSinglePhoto)
        {
            PhotoActivated?.Invoke(this, cluster.RepresentativePhotoId);
            return;
        }

        int expansion = Index?.GetExpansionZoom(cluster.ClusterId) ?? (int)MapViewport.ZoomMax + 1;
        if (expansion <= MapViewport.ZoomMax)
        {
            (double west, double south, double east, double north) =
                Index?.GetBounds(cluster.ClusterId) ?? (cluster.Lon, cluster.Lat, cluster.Lon, cluster.Lat);
            FlyToBounds(west, south, east, north);
            return;
        }

        if (_selectedClusterId == cluster.ClusterId)
            return;

        ClusterActivated?.Invoke(this, cluster);
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        BeginWheelZoom(e.Delta, e.GetPosition(this));
        e.Handled = true;
    }

    private void BeginWheelZoom(int delta, Point anchor)
    {
        CancelSettle();
        _zoomAnchor = anchor;
        _targetZoom = Math.Clamp((_zoomAnimating ? _targetZoom : Viewport.Zoom)
            + delta / 120.0 * WheelStep, Viewport.MinZoom, MapViewport.ZoomMax);
        // Se piden ya las teselas del nivel de destino para la vista que quedará alrededor del
        // ancla: cuando la animación llegue, estarán en memoria y el nivel cambiará de golpe.
        PrefetchWheelDestination(anchor);
        if (_zoomAnimating)
            return;

        _zoomAnimating = true;
        StartRendering();
    }

    private void PrefetchWheelDestination(Point anchor)
    {
        if (Tiles is null)
            return;

        var target = new MapViewport(Viewport.Width, Viewport.Height);
        target.SetView(Viewport.CenterLat, Viewport.CenterLon, Viewport.Zoom);
        target.ZoomAt(_targetZoom, anchor);
        int maxZoom = DetailTiles?.MaxZoom ?? Tiles.MaxZoom;
        int zoom = TileZoomOf(target.Zoom, maxZoom);
        foreach (VisibleTile tile in ComputeVisibleTiles(zoom, target, new Rect(0, 0, target.Width, target.Height)))
        {
            string key = TileKey(zoom, tile.X, tile.Y);
            if (_tiles.TryGetValue(key, out TileEntry? entry) && (entry.Requesting || entry.Bitmap is not null))
                continue;
            RequestTile(zoom, tile.X, tile.Y);
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleKey(e.Key))
            e.Handled = true;
    }

    /// <summary>Pruebas: aplica una tecla sin construir un evento WPF.</summary>
    internal void KeyDownForTest(Key key) => HandleKey(key);

    private bool HandleKey(Key key)
    {
        if (_markerMode)
            return HandleMarkerKey(key);

        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
            ? Math.Max(Viewport.Width, Viewport.Height) / 2
            : KeyPan;
        bool immediate = false;

        switch (key)
        {
            case Key.Left:
            case Key.Right:
            case Key.Up:
            case Key.Down:
                PanTowards(ArrowDirection(key), step);
                immediate = true;
                break;
            case Key.Add:
            case Key.OemPlus:
                ZoomIn();
                break;
            case Key.Subtract:
            case Key.OemMinus:
                ZoomOut();
                break;
            case Key.Home:
                FitAll();
                break;
            case Key.Enter:
                EnterMarkerMode();
                break;
            case Key.Escape:
                SelectionCleared?.Invoke(this, EventArgs.Empty);
                break;
            default:
                return false;
        }

        // Las flechas reservan un settle nuevo; +, − y Home lo cancelan dentro de FlyTo.
        // Escape y Enter no mueven la vista: el settle pendiente sigue siendo válido.
        if (immediate)
            AfterViewChanged(settle: true);
        return true;
    }

    /// <summary>Dirección en pantalla de una flecha: arriba es (0, −1), hacia el norte.</summary>
    internal static Vector ArrowDirection(Key key) => key switch
    {
        Key.Left => new Vector(-1, 0),
        Key.Right => new Vector(1, 0),
        Key.Up => new Vector(0, -1),
        _ => new Vector(0, 1),
    };

    /// <summary>
    /// Lleva la vista <paramref name="step"/> píxeles hacia <paramref name="direction"/>.
    /// <see cref="MapViewport.PanBy"/> arrastra el contenido, así que va con el signo contrario.
    /// </summary>
    internal void PanTowards(Vector direction, double step) =>
        Viewport.PanBy(-direction.X * step, -direction.Y * step);

    private void EnterMarkerMode()
    {
        if (_visibleMarkers.Count == 0)
            return;

        _markerMode = true;
        var center = new Point(Viewport.Width / 2, Viewport.Height / 2);
        _focused = _visibleMarkers.OrderBy(marker => (marker.Screen - center).LengthSquared).First();
        _focused.IsFocused = true;
        InvalidateVisual();
    }

    private bool HandleMarkerKey(Key key)
    {
        switch (key)
        {
            case Key.Escape:
                _markerMode = false;
                if (_focused is not null)
                    _focused.IsFocused = false;
                _focused = null;
                Focus();
                break;
            case Key.Enter:
            case Key.Space:
                if (_focused is not null)
                    ActivateMarker(_focused);
                break;
            case Key.Left:
            case Key.Right:
            case Key.Up:
            case Key.Down:
                MoveMarkerFocus(key);
                break;
            default:
                return false;
        }

        InvalidateVisual();
        return true;
    }

    private void MoveMarkerFocus(Key key)
    {
        if (_focused is null)
            return;

        Point origin = _focused.Screen;
        Vector direction = ArrowDirection(key);

        MapMarker? best = null;
        double bestDistance = double.MaxValue;
        foreach (MapMarker marker in _visibleMarkers)
        {
            if (ReferenceEquals(marker, _focused))
                continue;

            Vector delta = marker.Screen - origin;
            if (delta.Length < 1)
                continue;

            double dot = Vector.Multiply(delta, direction) / delta.Length;
            if (dot < Math.Cos(Math.PI / 4))
                continue;

            if (delta.Length < bestDistance)
            {
                bestDistance = delta.Length;
                best = marker;
            }
        }

        if (best is null)
        {
            double step = KeyPan;
            CancelSettle();
            PanTowards(direction, step);
            AfterViewChanged(settle: true);
            return;
        }

        _focused.IsFocused = false;
        _focused = best;
        _focused.IsFocused = true;
    }

    private readonly record struct VisibleTile(int X, int Y, Rect Rect);

    private sealed class TileEntry
    {
        public int Zoom { get; set; }

        public BitmapSource? Bitmap { get; set; }

        public BitmapSource? Labels { get; set; }

        public long Bytes { get; set; }

        public DateTime LastUsed { get; set; }

        public bool Requesting { get; set; }

        public bool Failed { get; set; }

        public DateTime? FailedAt { get; set; }

        public CancellationTokenSource? Cancellation { get; set; }
    }
}
