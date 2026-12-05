using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Audio;
using Argos.App.Common;
using Argos.App.Memory;
using Argos.App.Faces;
using Argos.App.Map;
using Argos.App.Negatives;
using Argos.Core.Analysis;
using Argos.Core.Audio;
using CoreAudioNotes = Argos.Core.Audio.AudioNotes;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Geo;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Scanning;
using Argos.Core.Search;
using Argos.Core.Settings;

namespace Argos.App.Shell;

/// <summary>
/// Estado compartido de la aplicación: ajustes, sesión de colección, motor, miniaturas y los
/// avisos de cambio que usan los demás módulos <c>app-*</c>. Una sola instancia; los ViewModels
/// la reciben por constructor.
/// </summary>
public sealed class AppServices
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Espera máxima a que el análisis termine su última escritura al cerrar la colección.</summary>
    private static readonly TimeSpan AnalysisStopTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Espera máxima a que los hilos de miniaturas suelten las bases al cerrar la colección.</summary>
    private static readonly TimeSpan ThumbnailStopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Espera máxima a que los escritores del navegador terminen al cerrar la colección.</summary>
    private static readonly TimeSpan WriterStopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Motivo del aviso cuando la colección está marcada como solo lectura en este ordenador.</summary>
    internal const string ReadOnlyBySettingReason =
        "Abierta en solo lectura (ajuste de este ordenador). Las fotos nuevas aparecerán cuando un " +
        "ordenador con escritura escanee la colección.";

    /// <summary>Espera máxima a que la precarga de teselas suelte el hilo al cerrar la colección.</summary>
    private static readonly TimeSpan TilePrefetchStopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Espera antes de recorrer una colección que ya tenía fotos, para que la red sirva primero la
    /// pantalla de llegada. El primer escaneo no espera.
    /// </summary>
    internal static readonly TimeSpan DefaultIncrementalScanDelay = TimeSpan.FromSeconds(8);

    private readonly AppSettingsStore _settingsStore;
    private readonly Func<EngineOptions, EngineClient>? _engineFactory;
    private readonly object _engineLock = new();
    private readonly object _scanLock = new();
    private readonly object _watcherLock = new();
    private readonly List<FolderChangeBatch> _folderBatches = new();
    private readonly SemaphoreSlim _folderBatchesGate = new(1, 1);
    private readonly List<Task> _folderBatchTasks = new();
    private CollectionWatcher? _collectionWatcher;

    private CollectionSession? _session;
    private TranscriptionQueue? _transcription;
    private ThumbnailLoader? _thumbs;
    private EngineClient? _engine;
    private ContentSearch? _contentSearch;
    private CancellationTokenSource? _scanCts;
    private Task? _scanTask;
    private ScanProgress? _currentScan;
    private readonly object _faceAutoLock = new();
    private CancellationTokenSource? _faceAutoCts;
    private Task _faceAutoTask = Task.CompletedTask;
    private Task _closeTask = Task.CompletedTask;
    private int _closing;
    private readonly object _interviewRecoveryLock = new();
    private CancellationTokenSource? _interviewRecoveryCts;
    private CollectionPrefetcher? _prefetcher;
    private bool _prefetchStarted;
    private MetadataSyncHost? _metadata;
    private readonly object _tilePrefetchLock = new();
    private CancellationTokenSource? _tilePrefetchCts;
    private Task _tilePrefetchTask = Task.CompletedTask;
    private bool _tilePrefetchRepeat;
    private int _tilePrefetchPassCount;
    private MapPrefetchState? _mapPrefetch;

    /// <summary>
    /// Fábrica del coordinador de metadatos; las pruebas inyectan un <c>IExifTool</c> falso o un
    /// host sin escritura. Null = el de la aplicación (ExifTool real, buscado en Ajustes).
    /// </summary>
    internal Func<CollectionSession, MetadataSyncHost>? MetadataHostFactory { get; set; }

    /// <summary>Crea el estado compartido a partir del almacén de ajustes y el servicio de diálogos.</summary>
    /// <param name="whisperHandler">Pruebas: manejador HTTP falso para la descarga del modelo de voz.</param>
    public AppServices(AppSettingsStore settingsStore, IDialogService dialogs,
        Func<EngineOptions, EngineClient>? engineFactory = null, LocalCache? localCache = null,
        HttpMessageHandler? whisperHandler = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        Dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _engineFactory = engineFactory;
        LocalCache = localCache ?? new LocalCache(LocalCache.DefaultRoot);
        Settings = settingsStore.Load();
        History = new NavigationHistory(Settings.NavigationHistoryCapacity);
        ShowFaces = new ShowFacesPreference(this);
        ViewState = new CollectionViewState(this);
        Interview = new InterviewController(this);
        Playback = new AudioPlayback(this);
        WhisperModel = new WhisperModelStore(Settings.Transcriber, WhisperInstallDirectory(Settings),
            AppContext.BaseDirectory, whisperHandler);
        WhisperModel.StatusChanged += OnWhisperModelStatusChanged;
    }

    /// <summary>Ajustes de usuario actuales.</summary>
    public AppSettings Settings { get; private set; }

    /// <summary>Tamaño de los divisores recordado por colección (tarea 117).</summary>
    public CollectionViewState ViewState { get; }

    /// <summary>Grabación de entrevistas: un único controlador por aplicación.</summary>
    public InterviewController Interview { get; }

    /// <summary>Reproductor único de notas de audio: nunca suenan dos a la vez.</summary>
    public AudioPlayback Playback { get; }

    /// <summary>
    /// Almacén del modelo grande de Whisper, uno por aplicación e independiente de la colección
    /// abierta (tarea 167). Se crea al arrancar y se libera al salir.
    /// </summary>
    public WhisperModelStore WhisperModel { get; }

    /// <summary>Libera la salida de audio al cerrar la aplicación.</summary>
    internal void DisposePlayback() => Playback.Dispose();

    /// <summary>Cancela una descarga en curso y libera el almacén del modelo de voz.</summary>
    internal void DisposeWhisperModel()
    {
        WhisperModel.StatusChanged -= OnWhisperModelStatusChanged;
        WhisperModel.Dispose();
    }

    private void OnWhisperModelStatusChanged(object? sender, WhisperModelStatus status)
    {
        // Con el modelo instalado, las notas pendientes pueden transcribirse sin reabrir la colección.
        TranscriptionQueue? transcription = Transcription;
        if (status.State == WhisperModelState.Installed)
            transcription?.Start();
    }

    private static string WhisperInstallDirectory(AppSettings settings)
    {
        // El almacén se crea al arrancar: cambiar ModelsPath en Ajustes se aplica al reiniciar.
        string root = string.IsNullOrWhiteSpace(settings.ModelsPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Argos", "models")
            : settings.ModelsPath;
        return Path.Combine(root, "whisper");
    }

    /// <summary>Notas de la colección abierta, o null sin sesión.</summary>
    public CoreAudioNotes? AudioNotes { get; private set; }

    /// <summary>Estado vivo de la cola de transcripción; lo conecta la sesión principal.</summary>
    public ITranscriptionStatus? TranscriptionStatus { get; set; }

    /// <summary>Foto con el foco o primera seleccionada de la pantalla activa, o null.</summary>
    internal Func<long?>? CurrentPhotoProvider { get; set; }

    private long? _viewerPhotoId;

    /// <summary>Foto que muestra el visor si está abierto, o null.</summary>
    internal long? ViewerPhotoId => _viewerPhotoId;

    /// <summary>El visor avisa de la foto que muestra para recordarla al cerrar la colección.</summary>
    internal void SetViewerPhoto(long photoId)
    {
        _viewerPhotoId = photoId;
        ViewerPhotoChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>El visor se cerró: la última foto vista vuelve a ser la de la pantalla activa.</summary>
    internal void ClearViewerPhoto()
    {
        _viewerPhotoId = null;
        ViewerPhotoChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cambia la foto que muestra el visor: la disponibilidad de la entrevista depende de ello.</summary>
    internal event EventHandler? ViewerPhotoChanged;

    /// <summary>Almacén de ajustes, para que los módulos usen sus operaciones de colecciones.</summary>
    internal AppSettingsStore SettingsStore => _settingsStore;

    /// <summary>Aplica un cambio a los ajustes, los guarda y avisa a quien escuche.</summary>
    /// <remarks>
    /// La escritura y el aviso ocurren siempre en el hilo de interfaz, se llame desde donde se
    /// llame: los suscriptores tocan propiedades y comandos de ViewModels que solo puede tocar ese
    /// hilo. Desde el hilo de interfaz es inmediato; desde otro hilo se encola sin bloquear. Sin
    /// aplicación WPF (pruebas) se ejecuta en el hilo que llama.
    /// </remarks>
    public void UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        if (change is null)
            throw new ArgumentNullException(nameof(change));

        RunOnDispatcher(() =>
        {
            string? previousExifTool = Settings.ExifToolPath;
            Settings = change(Settings);
            _settingsStore.Save(Settings);
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            if (!string.Equals(previousExifTool, Settings.ExifToolPath, StringComparison.Ordinal))
                _metadata?.RefreshExifTool();
        });
    }

    /// <summary>Se dispara cuando cambian los ajustes.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>
    /// Resultado de intentar renombrar una colección. Si no se pudo escribir en la colección, el nombre
    /// queda solo en <c>settings.json</c> y <see cref="Warning"/> explica por qué.
    /// </summary>
    internal sealed record CollectionNameSave(bool SavedInCollection, string? Warning);

    /// <summary>
    /// Adopta el nombre portable de la colección: si <c>_argos\collection.json</c> tiene nombre, manda
    /// ese, salvo que el nombre local esté pendiente de escribir (un renombrado que no pudo guardarse).
    /// El nombre queda en settings.json y, cuando la escritura está permitida, se guarda también en la
    /// colección para que viaje con ella.
    /// </summary>
    internal void AdoptCollection(string rootPath, bool writeToCollection)
    {
        string normalized = Path.GetFullPath(rootPath);
        CollectionEntry? local = _settingsStore.FindCollection(Settings, normalized);
        string? stored = CollectionIdentity.ReadName(normalized);
        bool pending = local?.NamePendingWrite == true;

        string name = pending && local is not null && !string.IsNullOrWhiteSpace(local.Name)
            ? local.Name
            : stored ?? _settingsStore.ResolveName(Settings, normalized);

        // Un renombrado pendiente se reintenta siempre; si nunca hubo fichero, se intenta escribirlo.
        if (writeToCollection && (pending || stored is null) &&
            CollectionIdentity.TryWriteName(normalized, name))
        {
            pending = false;
        }

        UpdateSettings(s => _settingsStore.SetNamePendingWrite(
            _settingsStore.AddOrTouchCollection(s, normalized, name) with { LastCollectionPath = normalized },
            normalized, pending));
    }

    /// <summary>
    /// Renombra la colección en los ajustes y escribe el nombre en ella si no está en solo lectura ni
    /// bloqueada por otro equipo. Si no se puede escribir, deja el nombre pendiente para reintentarlo.
    /// </summary>
    internal CollectionNameSave RenameCollection(string rootPath, string name)
    {
        string normalized = Path.GetFullPath(rootPath);
        string trimmed = name.Trim();

        if (!CanWriteCollectionName(normalized))
        {
            UpdateSettings(s => _settingsStore.RenameCollection(s, normalized, trimmed, namePendingWrite: true));
            return new(false,
                $"La colección está abierta en solo lectura o en otro equipo. El nombre «{trimmed}» " +
                "queda solo en este ordenador y se volverá a intentar al abrir la colección.");
        }

        if (!CollectionIdentity.TryWriteName(normalized, trimmed))
        {
            UpdateSettings(s => _settingsStore.RenameCollection(s, normalized, trimmed, namePendingWrite: true));
            return new(false,
                $"No he podido escribir {CollectionIdentity.FilePath(normalized)}. El nombre «{trimmed}» " +
                "queda solo en este ordenador y se volverá a intentar al abrir la colección.");
        }

        UpdateSettings(s => _settingsStore.RenameCollection(s, normalized, trimmed, namePendingWrite: false));
        return new(true, null);
    }

    private bool CanWriteCollectionName(string normalizedPath)
    {
        // El nombre viaja en `_argos\collection.json`: con la colección marcada como solo lectura
        // en este ordenador se guarda solo en settings.json y se reintenta al abrirla con escritura.
        if (IsReadOnlyBySetting(normalizedPath))
            return false;

        if (_session is { } session &&
            string.Equals(Path.GetFullPath(session.RootPath), normalizedPath, StringComparison.OrdinalIgnoreCase) &&
            session.ReadOnly)
        {
            return false;
        }

        string argosDir = Path.Combine(normalizedPath, CollectionCover.ArgosFolderName);
        return !CollectionLock.IsHeldByAnother(argosDir, CollectionSession.DefaultStaleAfter);
    }

    /// <summary>
    /// Despachador de la interfaz para las notificaciones que deben llegar a su hilo; null cuando no
    /// hay aplicación WPF (pruebas), en cuyo caso se ejecutan en el hilo que llama. Inyectable.
    /// </summary>
    internal Dispatcher? Dispatcher { get; set; } = Application.Current?.Dispatcher;

    /// <summary>
    /// Ejecuta la acción en el hilo de interfaz. Desde otro hilo no espera (BeginInvoke): esperar
    /// podría interbloquear si el hilo de interfaz está a su vez esperando al que llama.
    /// </summary>
    private void RunOnDispatcher(Action action)
    {
        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    /// <summary>Caché en disco local de la máquina: vista previa de Inicio y pantalla de llegada.</summary>
    public LocalCache LocalCache { get; }

    private Func<string, CollectionSession>? _openSession;

    /// <summary>Función que abre una sesión de colección; inyectable en pruebas.</summary>
    /// <remarks>Sin inyección aplica el ajuste de solo lectura de cada colección en este ordenador.</remarks>
    internal Func<string, CollectionSession> OpenSession
    {
        get => _openSession ?? OpenWithSettings;
        set => _openSession = value;
    }

    private CollectionSession OpenWithSettings(string rootPath) =>
        CollectionSession.Open(rootPath, OpenOptionsFor(rootPath));

    private bool IsReadOnlyBySetting(string rootPath) =>
        _settingsStore.FindCollection(Settings, rootPath)?.ReadOnly == true;

    private bool IsReadOnlyBySettingOrForeignLock(string rootPath)
    {
        if (IsReadOnlyBySetting(rootPath))
            return true;

        string argosDir = Path.Combine(Path.GetFullPath(rootPath), CollectionCover.ArgosFolderName);
        return CollectionLock.IsHeldByAnother(argosDir, CollectionSession.DefaultStaleAfter);
    }

    private CollectionOpenOptions OpenOptionsFor(string rootPath) =>
        IsReadOnlyBySetting(rootPath)
            ? new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: ReadOnlyBySettingReason)
            : new CollectionOpenOptions();

    /// <summary>Espera antes del escaneo incremental al abrir; inyectable en pruebas.</summary>
    internal TimeSpan IncrementalScanDelay { get; set; } = DefaultIncrementalScanDelay;

    /// <summary>Espera del escaneo diferido, cancelable; inyectable en pruebas.</summary>
    internal Func<TimeSpan, CancellationToken, Task> ScanDelay { get; set; } = Task.Delay;

    /// <summary>Servicio de diálogos modales.</summary>
    public IDialogService Dialogs { get; }

    /// <summary>Coordinador de navegación entre las pantallas y las ventanas de los módulos.</summary>
    public NavigationService Navigation { get; } = new();

    /// <summary>Historial de navegación con Atrás y Adelante, compartido por las pantallas.</summary>
    public NavigationHistory History { get; }

    /// <summary>Preferencia compartida de visibilidad de caras entre el visor y la vista previa.</summary>
    public ShowFacesPreference ShowFaces { get; }

    /// <summary>Sesión de colección abierta, o null en Inicio.</summary>
    public CollectionSession? Session => _session;

    /// <summary>Cola de transcripción de las notas de audio, o null sin colección.</summary>
    public TranscriptionQueue? Transcription => _transcription;

    /// <summary>Coordinador de la escritura de metadatos de la sesión, o null sin colección.</summary>
    public MetadataSyncHost? Metadata => _metadata;

    /// <summary>
    /// Acceso a los carretes de la colección abierta; null si no es de negativos. Los demás módulos
    /// lo usan para sugerencias, ficha e información sin leer <c>almendros.json</c> por su cuenta.
    /// </summary>
    public NegativesService? Negatives { get; private set; }

    /// <summary>Pantalla visible ahora mismo; la fija la ventana principal.</summary>
    public Screen? ActiveScreen { get; internal set; }

    /// <summary>Se dispara cuando cambia el estado de la escritura de metadatos.</summary>
    public event EventHandler? MetadataStatusChanged;

    /// <summary>Se dispara al abrir o cerrar una colección.</summary>
    public event EventHandler? SessionChanged;

    /// <summary>Recuento o selección de la pantalla activa para la barra de estado, o null.</summary>
    public string? ScreenStatus { get; private set; }

    /// <summary>Se dispara cuando cambia el estado de la pantalla activa.</summary>
    public event EventHandler? ScreenStatusChanged;

    /// <summary>Publica en la barra de estado el recuento o la selección de la pantalla activa.</summary>
    public void SetScreenStatus(string? text)
    {
        if (string.Equals(ScreenStatus, text, StringComparison.Ordinal))
            return;

        ScreenStatus = text;
        ScreenStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cliente del motor, perezoso: uno por proceso.</summary>
    public EngineClient Engine
    {
        get
        {
            lock (_engineLock)
            {
                if (_engine is null)
                {
                    var options = EngineClient.DefaultOptions(Settings);
                    _engine = _engineFactory is not null
                        ? _engineFactory(options)
                        : new EngineClient(options);
                }

                return _engine;
            }
        }
    }

    /// <summary>Cargador de miniaturas de la sesión abierta.</summary>
    /// <exception cref="InvalidOperationException">Si no hay colección abierta.</exception>
    public ThumbnailLoader Thumbs =>
        _thumbs ?? throw new InvalidOperationException("Las miniaturas necesitan una colección abierta.");

    private readonly Dictionary<string, TileStore> _tileStores = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pruebas visuales: sustituye el almacén real por uno con teselas falsas.</summary>
    internal Func<TileSource, TileStore>? TileStoreFactory { get; set; }

    /// <summary>Pruebas: raíz de la caché local de teselas; por defecto, %LOCALAPPDATA%\Argos\tiles.</summary>
    internal string LocalTileCacheRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "tiles");

    /// <summary>Pruebas: manejador HTTP falso para las descargas de teselas.</summary>
    internal HttpMessageHandler? TileHttpHandler { get; set; }

    /// <summary>Avance de la precarga de teselas del mapa, o null si no hay ninguna en marcha.</summary>
    public MapPrefetchState? MapPrefetch => _mapPrefetch;

    /// <summary>Se dispara cuando cambia el avance de la precarga de teselas.</summary>
    public event EventHandler? MapPrefetchChanged;

    /// <summary>Pruebas: fija el avance de la precarga sin descargar nada.</summary>
    internal void SetMapPrefetchForTest(MapPrefetchState? state)
    {
        _mapPrefetch = state;
        MapPrefetchChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Almacén de teselas del mapa para un origen (uno por estilo y proceso). Con una colección
    /// abierta, la caché vive en su carpeta para que viaje con ella: si es escribible, las teselas
    /// nuevas se guardan ahí y se leen primero de ahí; en solo lectura se leen de la colección y
    /// las nuevas van a la caché local, como sin colección. El tope sale de los ajustes.
    /// </summary>
    public TileStore GetTileStore(TileSource source) => GetTileStore(source, _session);

    /// <summary>
    /// Almacén de teselas para la sesión indicada. La precarga pasa la sesión que capturó al
    /// arrancar la pasada: así, si mientras tanto se cierra o cambia la colección, sigue leyendo y
    /// escribiendo en la suya y no en la que esté abierta en ese momento.
    /// </summary>
    internal TileStore GetTileStore(TileSource source, CollectionSession? session)
    {
        if (source is null)
            throw new ArgumentNullException(nameof(source));

        if (TileStoreFactory is { } factory)
            return factory(source);

        lock (_tileStores)
        {
            bool shared = ReferenceEquals(session, _session);
            if (shared && _tileStores.TryGetValue(source.Name, out TileStore? store))
                return store;

            (string writeRoot, IReadOnlyList<string> readRoots) = TileCacheRoots(session);
            if (shared && _tileStores.Count == 0
                && string.Equals(writeRoot, LocalTileCacheRoot, StringComparison.OrdinalIgnoreCase))
                DeleteRetiredTileCaches(LocalTileCacheRoot);
            // La caché portátil de la colección no se recorta con el tope local: su razón de ser es
            // tener la zona entera sin conexión. El tope de MapTileCacheMb sigue para la local.
            long maxBytes = session is { ReadOnly: false }
                ? long.MaxValue
                : Settings.MapTileCacheMb * 1024L * 1024L;
            store = new TileStore(source, writeRoot, maxBytes, TileHttpHandler, readRoots);
            if (shared)
                _tileStores[source.Name] = store;
            return store;
        }
    }

    /// <summary>Carpetas de escritura y de lectura (en orden) de la caché de teselas actual.</summary>
    internal (string WriteRoot, IReadOnlyList<string> ReadRoots) TileCacheRoots() => TileCacheRoots(_session);

    private (string WriteRoot, IReadOnlyList<string> ReadRoots) TileCacheRoots(CollectionSession? session)
    {
        string local = LocalTileCacheRoot;
        if (session is null)
            return (local, [local]);

        string collection = Path.Combine(session.ArgosDir, "tiles");
        return session.ReadOnly
            ? (local, [collection, local])
            : (collection, [collection, local]);
    }

    private bool IsSharedTileStore(TileStore store)
    {
        lock (_tileStores)
            return _tileStores.ContainsValue(store);
    }

    private void ResetTileStores()
    {
        List<TileStore> stores;
        lock (_tileStores)
        {
            stores = _tileStores.Values.ToList();
            _tileStores.Clear();
        }

        foreach (TileStore store in stores)
            store.Dispose();
    }

    // Las teselas de un origen retirado no se vuelven a usar; las de CARTO, además, solo traían
    // el aviso «API KEY REQUIRED» (tarea 70).
    private void DeleteRetiredTileCaches(string root)
    {
        foreach (string name in TileSource.RetiredCacheNames)
        {
            string directory = Path.Combine(root, name);
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"No puedo borrar la caché de teselas retirada {directory}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Búsqueda por contenido compartida por los módulos de la colección abierta, o null sin sesión.
    /// Una sola instantánea en memoria evita que cada módulo recargue la matriz de vectores.
    /// </summary>
    public ContentSearch? SharedContentSearch
    {
        get
        {
            CollectionSession? session = _session;
            return session is null ? null : _contentSearch ??= new ContentSearch(session, Engine);
        }
    }

    /// <summary>Avance del escaneo en curso, o null si no hay ninguno.</summary>
    public ScanProgress? CurrentScan => _currentScan;

    /// <summary>Se dispara con cada avance del escaneo.</summary>
    public event EventHandler? CurrentScanChanged;

    /// <summary>
    /// Se dispara con cada lote del vigilante ya aplicado a la base. Negativos lo usa para seguir
    /// los renombrados y las carpetas nuevas; no se lanza si el lote no se pudo aplicar.
    /// </summary>
    internal event EventHandler<FolderChangeBatch>? FolderChangesApplied;

    private bool _watchFailureNotified;
    private bool _folderBatchFailureNotified;

    /// <summary>
    /// Crea el acceso a los carretes solo en colecciones de negativos y hace la primera lectura.
    /// En las demás colecciones <see cref="Negatives"/> queda null y nada cambia.
    /// </summary>
    private void StartNegatives(CollectionSession session)
    {
        Negatives = null;
        if (!CollectionIdentity.ReadNegatives(session.RootPath))
            return;

        var service = new NegativesService(this, session.RootPath);
        Negatives = service;
        BackgroundTask.Run(service.RefreshAsync(), this,
            "No puedo leer los carretes", "El enlace de los carretes no se ha podido leer");
    }

    /// <summary>
    /// Crea el vigilante de la colección abierta. En las pruebas sin aplicación WPF no se crea:
    /// los cambios que la propia prueba hace en la carpeta no deben alterar su catálogo por sorpresa.
    /// </summary>
    private void StartCollectionWatcher(CollectionSession session)
    {
        if (Application.Current is null || IsClosing)
            return;

        _watchFailureNotified = false;
        _folderBatchFailureNotified = false;
        var watcher = new CollectionWatcher(session.RootPath);
        watcher.Changed += OnFolderBatch;
        watcher.Failed += OnWatcherFailed;
        lock (_watcherLock)
            _collectionWatcher = watcher;
        watcher.Start();
    }

    private void OnWatcherFailed(object? sender, Exception error)
    {
        Trace.TraceWarning(error.Message);
        if (_watchFailureNotified)
            return;

        _watchFailureNotified = true;
        Post(() => Dialogs.Toast(error.Message));
    }

    private void OnFolderBatch(object? sender, FolderChangeBatch batch)
    {
        lock (_watcherLock)
            _folderBatches.Add(batch);
        ScheduleFolderBatches();
    }

    /// <summary>Vacía la cola en segundo plano; si hay un escaneo en marcha, se espera a que acabe.</summary>
    private void ScheduleFolderBatches()
    {
        Task task = Task.Run(ApplyFolderBatchesAsync);
        lock (_watcherLock)
        {
            _folderBatchTasks.RemoveAll(completed => completed.IsCompleted);
            _folderBatchTasks.Add(task);
        }
    }

    private async Task ApplyFolderBatchesAsync()
    {
        await _folderBatchesGate.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                if (IsClosing || IsScanRunning)
                    return;

                FolderChangeBatch batch;
                lock (_watcherLock)
                {
                    if (_folderBatches.Count == 0)
                        return;
                    batch = _folderBatches[0];
                    _folderBatches.RemoveAt(0);
                }

                await ApplyFolderBatchAsync(batch).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo aplicar los cambios del disco: {ex.Message}");
        }
        finally
        {
            _folderBatchesGate.Release();
        }
    }

    private bool IsScanRunning
    {
        get
        {
            lock (_scanLock)
                return _scanCts is not null;
        }
    }

    private async Task ApplyFolderBatchAsync(FolderChangeBatch batch)
    {
        CollectionSession? session = _session;
        if (session is null || IsClosing)
            return;

        string root = session.RootPath;
        CollectionSession? temporary = null;
        try
        {
            CollectionSession work = session;
            if (session.ReadOnly)
            {
                temporary = await Task.Run(() => CollectionSession.Open(root)).ConfigureAwait(false);
                if (temporary.ReadOnly || IsClosing || !ReferenceEquals(_session, session))
                    return;
                work = temporary;
            }

            if (batch.Overflow)
            {
                // Un desbordamiento es un escaneo completo: pasa por el mismo camino que «Escanear»
                // para que un escaneo de usuario y éste se cancelen y esperen entre sí.
                Task scan = StartScan(work);
                if (!ReferenceEquals(work, session))
                {
                    CollectionSession owned = work;
                    temporary = null;
                    _ = scan.ContinueWith(_ => owned.Dispose(), TaskScheduler.Default);
                }
                return;
            }

            var scanner = new CollectionScanner(work);
            var renamedOld = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string oldPath, string newPath) in batch.Renamed)
            {
                if (scanner.RenameFolder(oldPath, newPath))
                    renamedOld.Add(oldPath);
            }

            foreach (string deleted in batch.Deleted)
            {
                if (renamedOld.Contains(deleted))
                    continue;
                // La carpeta pudo borrarse y recrearse entre el aviso y ahora: si existe, se escanea.
                if (Directory.Exists(RelPath.ToAbsolute(root, deleted)))
                    await scanner.ScanFolderAsync(deleted, null, CancellationToken.None).ConfigureAwait(false);
                else
                    scanner.MarkFolderMissing(deleted);
            }

            foreach (string changed in batch.ChangedFolders)
            {
                if (changed.Length == 0 || renamedOld.Contains(changed) || batch.Deleted.Contains(changed))
                    continue;
                if (Directory.Exists(RelPath.ToAbsolute(root, changed)))
                    await scanner.ScanFolderAsync(changed, null, CancellationToken.None).ConfigureAwait(false);
                else
                    scanner.MarkFolderMissing(changed);
            }

            Post(() => CurrentScanChanged?.Invoke(this, EventArgs.Empty));
            FolderChangesApplied?.Invoke(this, batch);
            if (Negatives is { } negatives)
            {
                BackgroundTask.Run(negatives.RefreshAsync(), this,
                    "No puedo actualizar los negativos", "El enlace de los carretes no se ha actualizado");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo aplicar los cambios de '{root}': {ex.Message}");
            if (!_folderBatchFailureNotified)
            {
                _folderBatchFailureNotified = true;
                Post(() => Dialogs.Toast(
                    $"No puedo aplicar los cambios del disco: {ex.Message}. Pulsa Escanear para ver lo nuevo."));
            }
        }
        finally
        {
            temporary?.Dispose();
        }
    }


    /// <summary>
    /// Pruebas: fija el avance del escaneo sin lanzar un escaneo real y avisa a quien escuche.
    /// En la aplicación el avance lo fija <see cref="OnScanProgress"/> bajo el cerrojo del escaneo.
    /// Salta a propósito la comprobación de la fuente (<c>_scanCts</c>) que hace <see cref="OnScanProgress"/>.
    /// </summary>
    internal void SetScanProgressForTest(ScanProgress? progress)
    {
        lock (_scanLock)
            _currentScan = progress;
        CurrentScanChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Empieza a abrir en segundo plano la colección que probablemente se abrirá, para que
    /// <see cref="OpenCollectionAsync"/> la encuentre lista. Solo una vez por ejecución y solo si la
    /// carpeta existe.
    /// </summary>
    public void StartPrefetch(string collectionPath)
    {
        if (collectionPath is null)
            throw new ArgumentNullException(nameof(collectionPath));
        if (_prefetchStarted || !Directory.Exists(collectionPath))
            return;

        _prefetchStarted = true;
        _prefetcher = new CollectionPrefetcher(path => OpenSession(path), LocalCache);
        _prefetcher.Start(collectionPath);
    }

    /// <summary>
    /// Descarta la apertura por adelantado de esta colección si todavía no se ha adoptado. Se usa
    /// al cambiar el modo de solo lectura: una sesión abierta para escritura no debe reutilizarse
    /// ni dejar copia ni miniaturas de una colección que pasa a leerse.
    /// </summary>
    internal void InvalidatePrefetch(string rootPath)
    {
        CollectionPrefetcher? prefetcher = _prefetcher;
        if (prefetcher is null || !prefetcher.IsForPath(rootPath))
            return;

        _prefetcher = null;
        _ = prefetcher.ReleaseAsync();
    }

    /// <summary>Pantalla de carga de la apertura de una colección (tarea 145).</summary>
    public OpeningProgress Opening { get; } = new(new OpeningTimes(OpeningTimes.DefaultPath));

    /// <summary>
    /// Abre una colección en segundo plano, la escanea si está vacía y navega a Principal, con la
    /// pantalla de carga <see cref="Opening"/> a la vista mientras tanto.
    /// </summary>
    public async Task OpenCollectionAsync(string rootPath)
    {
        if (rootPath is null)
            throw new ArgumentNullException(nameof(rootPath));

        string normalized = Path.GetFullPath(rootPath);
        string name = _settingsStore.FindCollection(Settings, normalized)?.Name
            ?? _settingsStore.ResolveName(Settings, normalized);
        Opening.Begin(normalized, name, closesPrevious: _session is not null);
        try
        {
            await OpenCollectionStepsAsync(rootPath);
        }
        finally
        {
            if (_session is not null && Opening.IsActive)
                Opening.Complete();
            else
                Opening.Cancel();
        }
    }

    private async Task OpenCollectionStepsAsync(string rootPath)
    {
        if (_session is not null)
        {
            Opening.Enter(OpeningStep.Closing);
            await YieldToRenderAsync();
        }

        await DetachAndCloseAsync(notify: false);
        Opening.Enter(OpeningStep.Database);

        PrefetchedCollection? prefetched = await TakePrefetchedAsync(rootPath);
        if (prefetched is not null && prefetched.Session.ReadOnly != IsReadOnlyBySetting(rootPath))
        {
            // El ajuste cambió después de abrirla por adelantado: se libera y se abre en el modo actual.
            PrefetchedCollection stale = prefetched;
            prefetched = null;
            await Task.Run(() => CollectionPrefetcher.Release(stale));
        }

        CollectionSession session;
        if (prefetched is not null)
        {
            session = prefetched.Session;
        }
        else
        {
            try
            {
                // Task.Run mantiene la E/S fuera del hilo de interfaz; sin ConfigureAwait(false) el
                // resto del método vuelve al hilo que lo llamó (el de interfaz en la aplicación).
                session = await Task.Run(() => OpenSession(rootPath));
            }
            catch (InvalidOperationException) when (!CollectionProbe.HasArgosData(rootPath))
            {
                // Una colección marcada como solo lectura todavía no tiene `argos.db`: no se puede
                // abrir en ese modo y hay que pedir que se desmarque para crearla.
                Dialogs.ShowError("No puedo abrir la colección",
                    "Esta colección aún no tiene datos de Argos. Desmarca \"Solo lectura\" para crearlos.");
                return;
            }
            catch (Exception ex) when (ex is CollectionNotFoundException or CollectionAccessException
                or IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"No puedo abrir '{rootPath}': {ex.Message}");
                Dialogs.ShowError("No puedo abrir la colección",
                    $"{rootPath} no está disponible. Comprueba que el disco o la unidad de red están conectados.");
                return;
            }
        }

        if (!session.Integrity.Ok && !IsReadOnlyBySettingOrForeignLock(rootPath))
        {
            // La reparación puede cerrar y reabrir la sesión: el cargador especulado se para antes
            // y se crea uno nuevo sobre la sesión definitiva. No se restaura si la lectura es por
            // ajuste propio o por el bloqueo de otro equipo: restaurar escribiría en la colección.
            if (prefetched is not null)
            {
                ThumbnailLoader speculative = prefetched.Thumbs;
                prefetched = null;
                await Task.Run(() => StopLoader(speculative));
            }

            CollectionSession? repaired = TryRepairIntegrity(rootPath, session);
            if (repaired is null)
                return;
            session = repaired;
        }

        Opening.Enter(OpeningStep.Services);
        await YieldToRenderAsync();
        _session = session;
        AudioNotes = new CoreAudioNotes(session);
        _transcription = new TranscriptionQueue(session, TranscriptionSettings(),
            () => WhisperModel.ModelPath);
        TranscriptionStatus = new TranscriptionStatusAdapter(this, _transcription);
        AudioNotes.Changed += (_, _) => _transcription?.Nudge();
        _transcription.Start();
        StartNegatives(session);
        StartCollectionWatcher(session);
        ResetTileStores();
        _metadata = MetadataHostFactory?.Invoke(session)
            ?? new MetadataSyncHost(session, exifTool: null, exifToolPath: () => Settings.ExifToolPath);
        _metadata.StatusChanged += OnMetadataStatusChanged;
        _thumbs = prefetched?.Thumbs ?? new ThumbnailLoader(session);
        // En solo lectura ThumbnailLoader no escribe recortes ni retratos: la precarga solo calienta memoria.
        StartFaceCropPrefetch(_thumbs);
        AdoptCollection(session.RootPath, writeToCollection: !session.ReadOnly);
        Opening.Enter(OpeningStep.Screens);
        await YieldToRenderAsync();
        // Primero se avisa de la sesión (la ventana pasa a Principal); el escaneo va después.
        Post(() => SessionChanged?.Invoke(this, EventArgs.Empty));
        _metadata.Start();
        TryReopenLastPhoto(session);
        // La recuperación no debe retrasar la apertura: va en segundo plano y se cancela al cerrar.
        StartInterviewRecovery(session);

        if (!session.ReadOnly)
        {
            bool firstScan = session.Db.Catalog.CountPhotos() == 0;
            Task scan = StartScan(session, firstScan ? TimeSpan.Zero : IncrementalScanDelay);
            // En una colección sin datos aún hay que esperar para poder mostrar las fotos; si ya
            // había datos, el escaneo incremental termina en segundo plano sin bloquear la rejilla.
            if (firstScan)
            {
                // Las pantallas se montan antes de que la pantalla de carga pase al escaneo.
                await YieldToRenderAsync();
                Opening.AddFirstScan();
                Opening.Enter(OpeningStep.FirstScan);
                await scan;
            }
        }
        else if (IsReadOnlyBySetting(session.RootPath))
        {
            // En solo lectura por el ajuste propio se buscan novedades sin escribir y, si las hay,
            // se pregunta antes de actualizar el catálogo con una sesión temporal escribible.
            _ = StartReadOnlyScan(session, IncrementalScanDelay);
        }

        StartTilePrefetch(session);
        // Las pantallas terminan de medirse y dibujarse antes de quitar la pantalla de carga.
        await YieldToRenderAsync();
    }

    /// <summary>
    /// Deja que la interfaz procese la cola hasta el dibujo antes de seguir, para que la pantalla de
    /// carga muestre el paso nuevo antes de un trabajo que ocupa el hilo de interfaz. Sin despachador
    /// (pruebas) no hace nada.
    /// </summary>
    private async Task YieldToRenderAsync()
    {
        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || !dispatcher.CheckAccess())
            return;

        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    /// <summary>Ajustes del transcriptor, con la carpeta de modelos configurada en Ajustes.</summary>
    private TranscriberSettings TranscriptionSettings()
    {
        TranscriberSettings settings = Settings.Transcriber;
        if (string.IsNullOrWhiteSpace(Settings.ModelsPath))
            return settings;

        string whisper = Path.Combine(Settings.ModelsPath, "whisper");
        return settings with
        {
            ModelPath = Path.Combine(whisper, TranscriberSettings.ModelFileName),
            VadModelPath = Path.Combine(whisper, TranscriberSettings.VadModelFileName),
        };
    }

    /// <summary>
    /// Vuelve a la carpeta de la última foto vista al abrir la colección (tarea 117), si el ajuste
    /// está activo y la foto sigue en el catálogo. Una foto desaparecida no impide abrir la colección.
    /// </summary>
    private void TryReopenLastPhoto(CollectionSession session)
    {
        if (!Settings.ReopenLastPhotoPerCollection)
            return;

        string? relPath = _settingsStore.FindCollection(Settings, session.RootPath)?.LastPhotoRelPath;
        if (string.IsNullOrEmpty(relPath))
            return;

        long? photoId = TryWithDatabase(s =>
        {
            Photo? photo = s.Db.Catalog.GetPhotoByPath(relPath);
            return photo is null || photo.Missing ? (long?)null : photo.Id;
        });
        if (photoId is not long id)
            return;

        int slash = relPath.LastIndexOf('/');
        string? folder = slash <= 0 ? null : relPath[..slash];
        Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPath = folder, IncludeSubfolders = false },
            SelectPhotoId = id,
        });
    }

    /// <summary>
    /// Ruta relativa de la foto que el usuario está mirando al cerrar la colección: la del visor
    /// si está abierto; si no, la del foco o primera selección de la pantalla activa.
    /// </summary>
    private string? CaptureLastPhotoRelPath()
    {
        long? photoId = _viewerPhotoId ?? CurrentPhotoProvider?.Invoke();
        if (photoId is not long id)
            return null;

        return TryWithDatabase(s => s.Db.Catalog.GetPhoto(id)?.RelPath);
    }

    /// <summary>Guarda la última foto vista de la colección que se cierra, si el ajuste está activo.</summary>
    private void SaveLastPhoto(CollectionSession session)
    {
        if (!Settings.ReopenLastPhotoPerCollection)
            return;

        string? relPath = CaptureLastPhotoRelPath();
        if (relPath is null)
            return;

        UpdateSettings(s => _settingsStore.SetCollectionLastPhoto(s, session.RootPath, relPath));
    }

    /// <summary>Toma la colección abierta por adelantado si es la que se pide; el precargador queda consumido.</summary>
    private async Task<PrefetchedCollection?> TakePrefetchedAsync(string rootPath)
    {
        CollectionPrefetcher? prefetcher = _prefetcher;
        _prefetcher = null;
        if (prefetcher is null)
            return null;

        return await prefetcher.TakeAsync(rootPath);
    }

    /// <summary>Para el cargador de miniaturas y espera a que suelte las bases.</summary>
    private static void StopLoader(ThumbnailLoader thumbs)
    {
        thumbs.Dispose();
        if (!thumbs.WaitForExit(ThumbnailStopTimeout))
            Trace.TraceWarning("Las miniaturas no se detuvieron a tiempo; se cierra la colección igualmente.");
    }

    /// <summary>
    /// Precarga en segundo plano los retratos de las personas para que la pestaña Personas se vea
    /// al instante. Lee las personas bajo el cerrojo del navegador; cerrar la colección lo cancela.
    /// </summary>
    private void StartFaceCropPrefetch(ThumbnailLoader thumbs)
    {
        // Se llama en el hilo de interfaz (también al adoptar una apertura especulativa), que es
        // donde se puede consultar el DPI; después la lectura y la precarga van a un hilo de fondo.
        thumbs.PixelsPerDip = ThumbnailLoader.DetectPixelsPerDip();
        _ = Task.Run(() =>
        {
            try
            {
                IReadOnlyList<ThumbnailLoader.PortraitRef>? covers =
                    TryWithDatabase(CollectionPrefetcher.ReadCovers);
                if (covers is not { Count: > 0 })
                    return;

                long[] faceIds = covers.Select(static cover => cover.FaceId).ToArray();
                _ = thumbs.PrefetchFaceCropsAsync(faceIds, CancellationToken.None);
                _ = thumbs.PrefetchPortraitsAsync(covers, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo precargar los retratos de las personas: {ex.Message}");
            }
        });
    }

    /// <summary>Tarea de la precarga, para las pruebas.</summary>
    internal Task TilePrefetchTask
    {
        get
        {
            lock (_tilePrefetchLock)
                return _tilePrefetchTask;
        }
    }

    /// <summary>Pasadas de precarga empezadas, para las pruebas.</summary>
    internal int TilePrefetchPassCount => Volatile.Read(ref _tilePrefetchPassCount);

    /// <summary>Pruebas: se llama al decidir que no hay otra pasada, ya retirado el CTS de la anterior.</summary>
    internal Action? TilePrefetchFinishedForTest { get; set; }

    /// <summary>Hay una repetición pedida para cuando acabe la pasada en curso.</summary>
    internal bool TilePrefetchRepeatPending
    {
        get
        {
            lock (_tilePrefetchLock)
                return _tilePrefetchRepeat;
        }
    }

    /// <summary>
    /// Pide la precarga si la colección es escribible. La llama la apertura de la colección y, más
    /// tarde, la pantalla Mapa cuando termina de leer el GPS pendiente. Si ya hay una pasada en
    /// curso, se marca para repetir al terminar en vez de perder la petición.
    /// </summary>
    internal void RequestTilePrefetch()
    {
        CollectionSession? session = _session;
        if (session is null || session.ReadOnly || IsClosing)
            return;

        lock (_tilePrefetchLock)
        {
            if (_tilePrefetchCts is not null)
            {
                _tilePrefetchRepeat = true;
                return;
            }
        }

        StartTilePrefetch(session);
    }

    /// <summary>
    /// Arranca, fuera del hilo de interfaz, la descarga de las teselas del mapa alrededor de las
    /// fotos con GPS. Solo en colecciones escribibles: en solo lectura la caché es local. La tarea
    /// se cancela al cerrar la colección y lo descargado queda para la siguiente vez.
    /// </summary>
    private void StartTilePrefetch(CollectionSession session)
    {
        if (session.ReadOnly)
            return;

        lock (_tilePrefetchLock)
        {
            if (_tilePrefetchCts is not null)
                return;

            var cts = new CancellationTokenSource();
            _tilePrefetchCts = cts;
            _tilePrefetchRepeat = false;
            _tilePrefetchTask = Task.Run(() => RunTilePrefetchAsync(session, cts));
        }
    }

    private async Task RunTilePrefetchAsync(CollectionSession session, CancellationTokenSource cts)
    {
        bool detached = false;
        try
        {
            while (true)
            {
                try
                {
                    await RunTilePrefetchPassAsync(session, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    // Cerrar la colección a media precarga es normal.
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo precargar las teselas del mapa: {ex.Message}");
                    PublishMapPrefetch(null, cts.Token);
                    break;
                }

                bool repeat;
                lock (_tilePrefetchLock)
                {
                    if (!ReferenceEquals(_tilePrefetchCts, cts) || cts.IsCancellationRequested
                        || IsClosing || !ReferenceEquals(_session, session))
                    {
                        break;
                    }

                    repeat = _tilePrefetchRepeat;
                    _tilePrefetchRepeat = false;
                    if (!repeat)
                    {
                        // Sin otra pasada, se retira el CTS en la misma sección crítica: una
                        // petición que llegue justo después tiene que arrancar una precarga nueva
                        // y no quedarse marcada para una pasada que ya está terminando.
                        _tilePrefetchCts = null;
                        detached = true;
                    }
                }

                if (repeat)
                    continue;

                TilePrefetchFinishedForTest?.Invoke();
                break;
            }
        }
        finally
        {
            bool dispose = detached;
            lock (_tilePrefetchLock)
            {
                if (ReferenceEquals(_tilePrefetchCts, cts))
                {
                    _tilePrefetchCts = null;
                    _tilePrefetchRepeat = false;
                    dispose = true;
                }
            }

            if (dispose)
                cts.Dispose();
        }
    }

    private async Task RunTilePrefetchPassAsync(CollectionSession session, CancellationToken ct)
    {
        IReadOnlyList<GeoPoint> points = ReadGeoPointsForPrefetch(session);
        if (points.Count == 0 || ct.IsCancellationRequested || !ReferenceEquals(_session, session))
            return;

        Interlocked.Increment(ref _tilePrefetchPassCount);

        TileSource baseSource = Settings.Theme == ThemeChoice.Light ? TileSource.Light : TileSource.Dark;
        int maxZoom = (int)MapViewport.ZoomMax;
        var owned = new List<TileStore>();
        TileStore StoreFor(TileSource source)
        {
            TileStore store = GetTileStore(source, session);
            if (!IsSharedTileStore(store))
                owned.Add(store);
            return store;
        }

        try
        {
            var targets = new List<TilePrefetchTarget>
            {
                new(StoreFor(baseSource), 0, Math.Min(baseSource.MaxZoom, maxZoom)),
            };
            if (baseSource.Labels is { } labels)
                targets.Add(new(StoreFor(labels), 0, Math.Min(labels.MaxZoom, maxZoom)));
            if (baseSource.Detail is { } detail)
                targets.Add(new(StoreFor(detail), baseSource.MaxZoom + 1, Math.Min(detail.MaxZoom, maxZoom)));

            var options = new TilePrefetchOptions(
                Settings.MapPrefetchBands.Select(band => new TilePrefetchBand(band.MaxZoom, band.RadiusMeters)).ToArray(),
                maxZoom,
                Settings.MapPrefetchRequestsPerSecond);
            var prefetcher = new TilePrefetcher(targets, options);
            IProgress<TilePrefetchProgress> progress = new Progress<TilePrefetchProgress>(value =>
                PublishMapPrefetch(new MapPrefetchState(true, value.Done, value.Total), ct));
            TilePrefetchResult result = await prefetcher.RunAsync(points, progress, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && ReferenceEquals(_session, session))
            {
                PublishMapPrefetch(result.Error is null
                    ? new MapPrefetchState(false, result.Total, result.Total)
                    : new MapPrefetchState(false, result.Total, result.Total, result.Error), ct);
            }
        }
        finally
        {
            foreach (TileStore store in owned)
                store.Dispose();
        }
    }

    private IReadOnlyList<GeoPoint> ReadGeoPointsForPrefetch(CollectionSession session)
    {
        lock (BrowserDatabase.Lock)
        {
            if (IsClosing || !ReferenceEquals(_session, session))
                return Array.Empty<GeoPoint>();
            return session.Db.Catalog.GetGeoPoints(null);
        }
    }

    private void PublishMapPrefetch(MapPrefetchState? state, CancellationToken? passToken = null)
    {
        if (passToken is { } token && !IsCurrentTilePrefetch(token))
            return;

        Post(() =>
        {
            _mapPrefetch = state;
            MapPrefetchChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private bool IsCurrentTilePrefetch(CancellationToken token)
    {
        lock (_tilePrefetchLock)
            return _tilePrefetchCts is { } cts && cts.Token == token;
    }

    /// <summary>Pruebas: comprueba que un informe tardío de una pasada cancelada no pisa el estado.</summary>
    internal void PublishMapPrefetchForTest(CancellationToken passToken, MapPrefetchState? state) =>
        PublishMapPrefetch(state, passToken);

    private void StopTilePrefetch()
    {
        CancellationTokenSource? cts;
        Task task;
        lock (_tilePrefetchLock)
        {
            cts = _tilePrefetchCts;
            _tilePrefetchCts = null;
            _tilePrefetchRepeat = false;
            task = _tilePrefetchTask;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ya se liberó al terminar la precarga.
            }

            if (!task.IsCompleted && task != Task.CompletedTask)
            {
                try
                {
                    task.Wait(TilePrefetchStopTimeout);
                }
                catch (AggregateException ex)
                {
                    Trace.TraceWarning($"La precarga de teselas terminó con error al cerrarla: {ex.Message}");
                }

                if (!task.IsCompleted)
                {
                    Trace.TraceWarning("La precarga de teselas no se detuvo a tiempo; se cierra la colección igualmente.");
                    _ = task.ContinueWith(_ => cts.Dispose(), TaskScheduler.Default);
                    cts = null;
                }
            }

            cts?.Dispose();
        }

        PublishMapPrefetch(null);
    }

    /// <summary>Vuelve a escanear la colección abierta con las reglas de escaneo actuales.</summary>
    public async Task RescanAsync()
    {
        CollectionSession? session = _session;
        if (session is null || session.ReadOnly)
            return;

        await StopScanAsync();
        await StartScan(session);
    }

    /// <summary>
    /// Cierra la colección sin bloquear el hilo que llama: la sesión desaparece al instante y la
    /// espera a escaneo, análisis, miniaturas y escrituras ocurre en segundo plano.
    /// </summary>
    public Task CloseCollectionAsync() => CloseCollectionCoreAsync();

    private async Task CloseCollectionCoreAsync()
    {
        // La recuperación en curso no debe seguir usando la sesión que se va a liberar.
        StopInterviewRecovery();

        // Sin ConfigureAwait(false) esta espera volvería al contexto capturado (el hilo de
        // interfaz) y CloseCollection(), que bloquea, se quedaría esperándose a sí mismo.
        try
        {
            await Interview.StopForCollectionCloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudo cerrar la entrevista al cerrar la colección: {ex.Message}");
        }

        await Task.WhenAll(DetachAndCloseAsync(notify: true), ReleasePrefetcherAsync()).ConfigureAwait(false);
    }

    /// <summary>Libera la colección especulada que nadie ha adoptado (cerrar la aplicación o la colección).</summary>
    private Task ReleasePrefetcherAsync()
    {
        CollectionPrefetcher? prefetcher = _prefetcher;
        _prefetcher = null;
        return prefetcher?.ReleaseAsync() ?? Task.CompletedTask;
    }

    /// <summary>Versión bloqueante de <see cref="CloseCollectionAsync"/>, para hilos que no son de interfaz.</summary>
    public void CloseCollection() => CloseCollectionAsync().GetAwaiter().GetResult();

    /// <summary>Pide a quien tenga escrituras diferidas (p. ej. notas con debounce) que las vuelque ya.</summary>
    internal event EventHandler? FlushRequested;

    /// <summary>Vuelca las escrituras diferidas; se llama antes de deshacer o rehacer.</summary>
    internal void RequestFlush() => FlushRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>True mientras se cierra una colección: quien escribe en la base debe abandonar.</summary>
    internal bool IsClosing => Volatile.Read(ref _closing) > 0;

    /// <summary>
    /// Ejecuta <paramref name="action"/> con la sesión abierta bajo el cerrojo del navegador, o
    /// devuelve <c>false</c> sin tocar la base si no hay sesión o se está cerrando la colección.
    /// Todo acceso a la base del navegador pasa por aquí para que el cierre no espere a los
    /// escritores (el límite <c>WriterStopTimeout</c> queda como salvaguarda).
    /// </summary>
    internal bool TryWithDatabase(Action<CollectionSession> action)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        if (_session is null || IsClosing)
            return false;

        lock (BrowserDatabase.Lock)
        {
            // La sesión pudo liberarse (o cambiarse) mientras se esperaba el cerrojo: se re-lee
            // dentro para no escribir sobre una sesión ya cerrada.
            CollectionSession? session = _session;
            if (session is null || IsClosing)
                return false;
            action(session);
            return true;
        }
    }

    /// <summary>
    /// Igual que <see cref="TryWithDatabase(Action{CollectionSession})"/> para lecturas: devuelve
    /// el valor leído, o <c>default</c> si no hay sesión o se está cerrando la colección.
    /// </summary>
    internal T? TryWithDatabase<T>(Func<CollectionSession, T> read)
    {
        if (read is null)
            throw new ArgumentNullException(nameof(read));

        if (_session is null || IsClosing)
            return default;

        lock (BrowserDatabase.Lock)
        {
            CollectionSession? session = _session;
            if (session is null || IsClosing)
                return default;
            return read(session);
        }
    }

    private long _catalogVersion;

    /// <summary>
    /// Contador que sube con cada cambio observable del catálogo (fotos, caras, análisis). Las
    /// pantallas guardadas en <see cref="ScreenHost"/> lo comparan al volver para recargar solo si
    /// algo cambió de verdad.
    /// </summary>
    public long CatalogVersion => Interlocked.Read(ref _catalogVersion);

    /// <summary>Se dispara con las fotos que han cambiado (etiquetado, escaneo, análisis).</summary>
    public event EventHandler<IReadOnlyCollection<long>>? PhotosChanged;

    /// <summary>Avisa de que han cambiado las fotos indicadas.</summary>
    public void RaisePhotosChanged(IReadOnlyCollection<long> ids)
    {
        Interlocked.Increment(ref _catalogVersion);
        PhotosChanged?.Invoke(this, ids);
        _metadata?.NotifyPendingChanged();
    }

    /// <summary>Se dispara cuando cambian personas o caras.</summary>
    public event EventHandler? FacesChanged;

    /// <summary>Avisa de que han cambiado personas o caras.</summary>
    public void RaiseFacesChanged()
    {
        Interlocked.Increment(ref _catalogVersion);
        FacesChanged?.Invoke(this, EventArgs.Empty);
        _metadata?.NotifyPendingChanged();
    }

    private AnalysisJob? _currentJob;

    /// <summary>Análisis en curso, para la barra de estado.</summary>
    public AnalysisJob? CurrentJob
    {
        get => _currentJob;
        set
        {
            _currentJob = value;
            // El análisis puede fijarlo desde un hilo de fondo; el aviso va al de interfaz.
            Post(() => CurrentJobChanged?.Invoke(this, EventArgs.Empty));
        }
    }

    /// <summary>Se dispara al empezar o terminar un análisis.</summary>
    public event EventHandler? CurrentJobChanged;

    /// <summary>
    /// Publica el trabajo automático como actual si no hay otro en marcha. Comprobar y publicar
    /// ocurre bajo el mismo cerrojo que la búsqueda automática, para que no se lancen dos a la vez.
    /// </summary>
    internal bool TryBeginFaceJob(AnalysisJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        lock (_faceAutoLock)
        {
            if (_faceAutoTask is { IsCompleted: false }
                || _currentJob is { State: JobState.Running or JobState.Paused })
            {
                return false;
            }

            _currentJob = job;
        }

        Post(() => CurrentJobChanged?.Invoke(this, EventArgs.Empty));
        return true;
    }

    /// <summary>Se dispara cuando un análisis termina, para que la mesa de caras se recargue.</summary>
    public event EventHandler? AnalysisFinished;

    /// <summary>Avisa de que un análisis terminó y quien lo muestre debe recargar.</summary>
    public void RaiseAnalysisFinished() => AnalysisFinished?.Invoke(this, EventArgs.Empty);

    /// <summary>Ya se ha avisado en esta sesión de un análisis interrumpido (para no repetir el aviso).</summary>
    public bool AnalysisInterruptedNoticeShown { get; set; }

    private Task StartScan(CollectionSession session, TimeSpan delay = default)
    {
        var scanner = new CollectionScanner(session);
        var tracker = new ScanChangeTracker();
        scanner.PhotosChanged += tracker.OnChanged;
        scanner.PhotosChanged += (_, ids) => RaisePhotosChanged(ids);

        var cts = new CancellationTokenSource();
        var progress = new Progress<ScanProgress>(value => OnScanProgress(cts, value));
        Task task = RunScanAsync(scanner, session, progress, cts, delay, tracker, autoFaces: true);

        lock (_scanLock)
        {
            _scanCts = cts;
            _scanTask = task;
        }

        return task;
    }

    /// <summary>Tarea del escaneo al abrir, para las pruebas.</summary>
    internal Task ScanTask
    {
        get
        {
            lock (_scanLock)
                return _scanTask ?? Task.CompletedTask;
        }
    }

    /// <summary>
    /// Busca novedades en una colección de solo lectura por el ajuste propio, sin escribir nada.
    /// Si las hay, pregunta y, si se acepta, las aplica con una sesión temporal escribible.
    /// </summary>
    private Task StartReadOnlyScan(CollectionSession session, TimeSpan delay)
    {
        var cts = new CancellationTokenSource();
        Task task = RunReadOnlyScanAsync(session, delay, cts);

        lock (_scanLock)
        {
            _scanCts = cts;
            _scanTask = task;
        }

        return task;
    }

    private async Task RunReadOnlyScanAsync(CollectionSession readOnly, TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await ScanDelay(delay, cts.Token).ConfigureAwait(false);

            var scanner = new CollectionScanner(readOnly);
            ScanChanges changes = await scanner.DetectChangesAsync(cts.Token).ConfigureAwait(false);
            if (!changes.HasChanges)
                return;

            string name = _settingsStore.ResolveName(Settings, readOnly.RootPath);
            bool add = await ConfirmOnUiAsync($"Novedades en «{name}»", BuildNoveltiesMessage(changes),
                "Añadir", "Ahora no", cts.Token).ConfigureAwait(false);
            if (!add)
                return;

            await RunTemporaryScanAsync(readOnly, cts).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cerrar o cambiar de colección a media búsqueda es normal.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo buscar novedades en '{readOnly.RootPath}': {ex.Message}");
            Post(() => Dialogs.ShowError("No puedo buscar las fotos",
                $"La colección se ha abierto, pero la búsqueda de novedades falló: {ex.Message}"));
        }
        finally
        {
            CompleteScan(cts, owner: true);
        }
    }

    private async Task RunTemporaryScanAsync(CollectionSession readOnly, CancellationTokenSource cts)
    {
        CollectionSession temp;
        try
        {
            temp = await Task.Run(() => CollectionSession.Open(readOnly.RootPath), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo abrir la colección para escribir: {ex.Message}");
            Post(() => Dialogs.ShowError("No puedo actualizar la colección",
                $"No he podido abrir «{readOnly.RootPath}» para escribir: {ex.Message}. Las fotos no se han tocado."));
            return;
        }

        AnalysisJob? tempJob = null;
        try
        {
            if (temp.ReadOnly)
            {
                string reason = temp.ReadOnlyReason ?? "otro equipo la tiene abierta o la base no es escribible";
                Post(() => Dialogs.ShowError("No puedo actualizar la colección",
                    $"No he podido abrir «{readOnly.RootPath}» para escribir: {reason}. Las fotos no se han tocado."));
                return;
            }

            if (IsClosing || !ReferenceEquals(_session, readOnly))
                return;

            var scanner = new CollectionScanner(temp);
            var tracker = new ScanChangeTracker();
            scanner.PhotosChanged += tracker.OnChanged;
            scanner.PhotosChanged += (_, ids) => RaisePhotosChanged(ids);
            var progress = new Progress<ScanProgress>(value => OnScanProgress(cts, value));

            bool success = await RunScanAsync(scanner, temp, progress, cts, TimeSpan.Zero, tracker,
                autoFaces: false, owner: false).ConfigureAwait(false);
            if (success && tracker.Ids.Count > 0 && Settings.AutoDetectFaces && !cts.IsCancellationRequested)
                tempJob = await RunFaceAutoDetectionAsync(temp, tracker.Ids, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            temp.Dispose();
            if (tempJob is not null && ReferenceEquals(CurrentJob, tempJob))
                CurrentJob = null;
        }
    }

    /// <summary>Pregunta en el hilo de interfaz y devuelve si se aceptó, sin bloquear al llamante.</summary>
    private Task<bool> ConfirmOnUiAsync(string title, string message, string confirmText, string cancelText,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Show()
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }

            try
            {
                tcs.TrySetResult(Dialogs.Confirm(title, message, confirmText, danger: false, cancelText));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                tcs.TrySetException(ex);
            }
        }

        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            Show();
        else
            dispatcher.BeginInvoke(Show);

        return tcs.Task.WaitAsync(ct);
    }

    /// <summary>Texto del aviso de novedades, con singular y plural y omitiendo lo que está a cero.</summary>
    private static string BuildNoveltiesMessage(ScanChanges changes)
    {
        int changed = changes.Updated + changes.Moved;
        var parts = new List<string>();
        if (changes.Added > 0)
            parts.Add(CountText(changes.Added, "foto nueva", "fotos nuevas"));
        if (changed > 0)
            parts.Add(CountText(changed, "cambiada", "cambiadas"));
        if (changes.Missing > 0)
            parts.Add(changes.Missing == 1 ? "1 que ya no está" : $"{changes.Missing} que ya no están");

        string list = parts.Count switch
        {
            1 => parts[0],
            2 => $"{parts[0]} y {parts[1]}",
            _ => $"{string.Join(", ", parts.Take(parts.Count - 1))} y {parts[^1]}",
        };

        return $"Hay {list}. ¿Las añado a la colección? Solo se actualiza el catálogo de Argos (_argos); " +
               "las fotos no se tocan.";
    }

    private static string CountText(int count, string singular, string plural) =>
        $"{count.ToString("N0", Spanish)} {(count == 1 ? singular : plural)}";

    /// <summary>
    /// Tras un escaneo, calienta `thumbs.db` en segundo plano con las miniaturas que falten, para
    /// que abrir una carpeta sea instantáneo. No bloquea ni avisa; si algo falla, se traza.
    /// </summary>
    private void StartThumbnailPregeneration(CollectionSession session)
    {
        ThumbnailLoader? thumbs = _thumbs;
        if (thumbs is null || session.ReadOnly || IsClosing || !ReferenceEquals(_session, session))
            return;

        try
        {
            _ = thumbs.PregenerateAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo pregenerar las miniaturas: {ex.Message}");
        }
    }

    private async Task<bool> RunScanAsync(CollectionScanner scanner, CollectionSession session,
        IProgress<ScanProgress> progress, CancellationTokenSource cts, TimeSpan delay, ScanChangeTracker tracker,
        bool autoFaces, bool owner = true)
    {
        bool success = false;
        try
        {
            if (delay > TimeSpan.Zero)
                await ScanDelay(delay, cts.Token).ConfigureAwait(false);
            await scanner.ScanAsync(progress, cts.Token).ConfigureAwait(false);
            success = true;
        }
        catch (OperationCanceledException)
        {
            // Cerrar la colección a media exploración es normal.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo escanear la colección: {ex.Message}");
            Post(() => Dialogs.ShowError("No puedo buscar las fotos",
                $"La colección se ha abierto, pero la búsqueda de fotos falló: {ex.Message}"));
        }
        finally
        {
            if (CompleteScan(cts, owner))
            {
                StartThumbnailPregeneration(session);
                // En las pruebas sin aplicación WPF no se lanza la lectura de GPS: escribiría en la
                // base desde un hilo de fondo mientras la prueba prepara sus propios datos.
                if (Application.Current is not null && ReferenceEquals(_session, session))
                    _metadata?.RequestGpsRead();
            }
        }

        if (success && autoFaces && tracker.Ids.Count > 0)
            StartFaceAutoDetection(session, tracker.Ids);

        return success;
    }

    /// <summary>
    /// Retira la fuente del escaneo si es la dueña y avisa de que terminó. Devuelve si esta
    /// llamada retiró la fuente; las búsquedas auxiliares solo esperan a CloseCollection.
    /// </summary>
    private bool CompleteScan(CancellationTokenSource cts, bool owner)
    {
        bool ownsRegistration;
        lock (_scanLock)
        {
            ownsRegistration = owner && ReferenceEquals(_scanCts, cts);
            if (ReferenceEquals(_scanCts, cts))
            {
                // Se limpia bajo el mismo cerrojo que la propiedad: un progreso rezagado ya
                // no puede reactivar la barra después de terminar el escaneo.
                _currentScan = null;
            }

            if (ownsRegistration)
            {
                _scanCts = null;
                _scanTask = null;
            }
        }

        if (ownsRegistration)
            cts.Dispose();

        // El escaneo termina en un hilo de fondo: el aviso va al hilo de interfaz.
        Post(() => CurrentScanChanged?.Invoke(this, EventArgs.Empty));
        if (!IsClosing)
            ScheduleFolderBatches();
        return ownsRegistration;
    }

    /// <summary>Lanza en segundo plano la búsqueda de caras de las fotos que acaba de tocar el escaneo.</summary>
    private void StartFaceAutoDetection(CollectionSession session, IReadOnlyCollection<long> photoIds)
    {
        if (photoIds.Count == 0 || !Settings.AutoDetectFaces || IsClosing || !ReferenceEquals(_session, session))
            return;

        lock (_faceAutoLock)
        {
            if (_faceAutoTask is { IsCompleted: false })
            {
                Trace.TraceInformation("Ya hay una búsqueda automática de caras en marcha; se omite.");
                return;
            }

            var cts = new CancellationTokenSource();
            _faceAutoCts = cts;
            Task task = new FaceAutoDetector(this).RunAsync(session, photoIds, cts.Token);
            _faceAutoTask = task;
            _ = task.ContinueWith(_ => ClearFaceAutoTask(task, cts), TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Ejecuta la búsqueda automática sobre una sesión temporal y la registra igual que las
    /// normales, para que el cierre de la colección espere siempre a que termine.
    /// </summary>
    internal async Task<AnalysisJob?> RunFaceAutoDetectionAsync(CollectionSession session,
        IReadOnlyCollection<long> photoIds, CancellationToken ct)
    {
        if (photoIds.Count == 0 || !Settings.AutoDetectFaces)
            return null;

        var detector = new FaceAutoDetector(this);
        Task task;
        lock (_faceAutoLock)
        {
            if (_faceAutoTask is { IsCompleted: false })
            {
                Trace.TraceInformation("Ya hay una búsqueda automática de caras en marcha; se omite.");
                return null;
            }

            task = detector.RunAsync(session, photoIds, ct);
            _faceAutoTask = task;
        }

        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            ClearFaceAutoTask(task, null);
        }

        return detector.Job;
    }

    private void ClearFaceAutoTask(Task task, CancellationTokenSource? cts)
    {
        lock (_faceAutoLock)
        {
            if (ReferenceEquals(_faceAutoTask, task))
            {
                _faceAutoCts = null;
                _faceAutoTask = Task.CompletedTask;
            }
        }

        cts?.Dispose();
    }

    private async Task StopFaceAutoDetectionAsync()
    {
        CancellationTokenSource? cts;
        Task task;
        lock (_faceAutoLock)
        {
            cts = _faceAutoCts;
            task = _faceAutoTask;
            _faceAutoCts = null;
            _faceAutoTask = Task.CompletedTask;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // La búsqueda terminó justo antes de pedirle que pare.
        }

        if (task != Task.CompletedTask)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"La búsqueda automática de caras terminó con error al cerrar: {ex.Message}");
            }
        }

        cts?.Dispose();
    }

    private async Task StopScanAsync()
    {
        CancellationTokenSource? cts;
        Task? scan;
        lock (_scanLock)
        {
            cts = _scanCts;
            scan = _scanTask;
            _scanCts = null;
            _scanTask = null;
            _currentScan = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ya se liberó al terminar el escaneo.
        }

        if (scan is not null)
        {
            try
            {
                await scan.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // El fallo del escaneo ya se registró en RunScanAsync.
            }
        }

        cts?.Dispose();
        Post(() => CurrentScanChanged?.Invoke(this, EventArgs.Empty));
    }

    internal void OnScanProgress(CancellationTokenSource cts, ScanProgress progress)
    {
        lock (_scanLock)
        {
            // Un progreso que llega tarde, con el escaneo ya terminado, no debe reactivar la barra.
            if (!ReferenceEquals(_scanCts, cts))
                return;

            _currentScan = progress;
        }

        // El progreso puede informarse desde el hilo del escaneo: el aviso va al de interfaz.
        Post(() =>
        {
            if (Opening.IsActive)
                Opening.Detail = string.Format(CultureInfo.CurrentCulture, "{0:N0} fotos vistas, {1:N0} leídas",
                    progress.FilesSeen, progress.FilesProcessed);
            CurrentScanChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private CollectionSession? TryRepairIntegrity(string rootPath, CollectionSession session)
    {
        string? backup = session.Integrity.LatestBackup;
        if (backup is null)
        {
            Dialogs.ShowError("La base de datos de esta colección está dañada",
                "No hay ninguna copia de seguridad que restaurar. La colección se abrirá en solo lectura.");
            return session;
        }

        string when = File.GetLastWriteTime(backup).ToString("g", Spanish);
        bool restore = Dialogs.Confirm("La base de datos de esta colección está dañada",
            $"Argos puede recuperar la copia buena más reciente, del {when}. Las fotos no se ven afectadas.",
            $"Restaurar copia del {when}");
        if (!restore)
            return session;

        session.Dispose();
        try
        {
            CollectionProbe.RestoreBackup(rootPath, backup);
            return CollectionSession.Open(rootPath);
        }
        catch (Exception ex) when (ex is CollectionNotFoundException or CollectionAccessException
            or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo restaurar la copia de '{rootPath}': {ex.Message}");
            Dialogs.ShowError("No puedo abrir la colección",
                $"{rootPath} no está disponible tras restaurar la copia. Comprueba que el disco está conectado.");
            return null;
        }
    }

    /// <summary>Empieza la recuperación de entrevistas pendientes, cancelable al cerrar la colección.</summary>
    private void StartInterviewRecovery(CollectionSession session)
    {
        StopInterviewRecovery();

        var cts = new CancellationTokenSource();
        lock (_interviewRecoveryLock)
            _interviewRecoveryCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Interview.RecoverPendingAsync(session, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"La recuperación de entrevistas terminó con error: {ex.Message}");
            }
            finally
            {
                lock (_interviewRecoveryLock)
                {
                    if (ReferenceEquals(_interviewRecoveryCts, cts))
                        _interviewRecoveryCts = null;
                }
                cts.Dispose();
            }
        });
    }

    /// <summary>Pide a la recuperación de entrevistas que termine; no espera a que lo haga.</summary>
    private void StopInterviewRecovery()
    {
        CancellationTokenSource? cts;
        lock (_interviewRecoveryLock)
        {
            cts = _interviewRecoveryCts;
            _interviewRecoveryCts = null;
        }

        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Terminó mientras se pedía la cancelación.
        }
    }

    /// <summary>
    /// Retira la sesión y sus recursos del estado visible (en el hilo que llama) y devuelve la tarea
    /// que los libera en segundo plano. Sin nada abierto, devuelve el cierre pendiente si lo hay.
    /// </summary>
    private Task DetachAndCloseAsync(bool notify)
    {
        StopInterviewRecovery();
        StopTilePrefetch();
        CollectionWatcher? watcher;
        Task folderBatches;
        lock (_watcherLock)
        {
            watcher = _collectionWatcher;
            _collectionWatcher = null;
            _folderBatches.Clear();
            folderBatches = Task.WhenAll(_folderBatchTasks.ToArray());
            _folderBatchTasks.Clear();
        }
        watcher?.Dispose();
        CollectionSession? session = _session;
        ThumbnailLoader? thumbs = _thumbs;
        EngineClient? engine = _engine;
        AnalysisJob? job = _currentJob;
        MetadataSyncHost? metadata = _metadata;
        TranscriptionQueue? transcription = _transcription;
        if (session is null && thumbs is null && engine is null && job is null && metadata is null &&
            transcription is null)
            return _closeTask;

        if (session is not null)
            SaveLastPhoto(session);

        Interlocked.Increment(ref _closing);
        _session = null;
        AudioNotes = null;
        Playback.Stop();
        Negatives = null;
        _thumbs = null;
        _engine = null;
        _contentSearch = null;
        _metadata = null;
        (TranscriptionStatus as IDisposable)?.Dispose();
        TranscriptionStatus = null;
        _transcription = null;
        ResetTileStores();
        CurrentJob = null;
        AnalysisInterruptedNoticeShown = false;
        if (metadata is not null)
            metadata.StatusChanged -= OnMetadataStatusChanged;
        if (notify)
        {
            Post(() => SessionChanged?.Invoke(this, EventArgs.Empty));
            Post(() => MetadataStatusChanged?.Invoke(this, EventArgs.Empty));
        }

        _closeTask = ReleaseAsync(_closeTask, folderBatches, session, thumbs, engine, job, metadata,
            transcription);
        return _closeTask;
    }

    private void OnMetadataStatusChanged(object? sender, MetadataStatus? status) =>
        Post(() => MetadataStatusChanged?.Invoke(this, EventArgs.Empty));

    private async Task ReleaseAsync(Task previous, Task folderBatches, CollectionSession? session,
        ThumbnailLoader? thumbs, EngineClient? engine, AnalysisJob? job, MetadataSyncHost? metadata,
        TranscriptionQueue? transcription)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"El cierre anterior de la colección falló: {ex.Message}");
            }

            if (transcription is not null)
            {
                try
                {
                    await transcription.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No se pudo parar la transcripción al cerrar la colección: {ex.Message}");
                }

                await transcription.DisposeAsync().ConfigureAwait(false);
            }

            await StopScanAsync().ConfigureAwait(false);
            await StopFaceAutoDetectionAsync().ConfigureAwait(false);
            // Un lote del vigilante puede estar usando la sesión: se espera antes de liberarla.
            try
            {
                await folderBatches.WaitAsync(WriterStopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Trace.TraceWarning("Un lote de cambios del disco no terminó a tiempo; se cierra la colección igualmente.");
            }
            await Task.Run(() => ReleaseBlocking(session, thumbs, engine, job, metadata)).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _closing);
        }
    }

    private void ReleaseBlocking(CollectionSession? session, ThumbnailLoader? thumbs, EngineClient? engine,
        AnalysisJob? job, MetadataSyncHost? metadata)
    {
        // La escritura de metadatos espera (con límite) a su tanda en curso; lo que quede pendiente
        // seguirá en metadata_dirty para la próxima sesión.
        metadata?.Dispose();

        // El análisis es reanudable: se pide que pare y se espera a su última escritura antes de
        // liberar las bases, para no dejarlas bloqueadas a medias.
        if (job is not null)
        {
            job.RequestStop();
            if (!job.WaitForStop(AnalysisStopTimeout))
                Trace.TraceWarning("El análisis no se detuvo a tiempo; se cierra la colección igualmente.");
        }

        if (thumbs is not null)
        {
            // Dispose cancela sin bloquear; se espera a los hilos para que no escriban en las
            // bases de miniaturas después de liberarlas.
            thumbs.Dispose();
            if (!thumbs.WaitForExit(ThumbnailStopTimeout))
                Trace.TraceWarning("Las miniaturas no se detuvieron a tiempo; se cierra la colección igualmente.");
        }

        // Con IsClosing activo los escritores abandonan; se espera (con límite) a los que ya
        // tenían el cerrojo del navegador para no liberar la base bajo sus pies.
        if (engine is not null)
            engine.DisposeAsync().AsTask().GetAwaiter().GetResult();

        // La base se libera con el cerrojo tomado: un lector de fondo que llegue justo después
        // de esperar a los escritores no puede usar la conexión mientras se cierra.
        bool locked = Monitor.TryEnter(BrowserDatabase.Lock, WriterStopTimeout);
        if (!locked)
            Trace.TraceWarning("Los escritores no terminaron a tiempo; se cierra la colección igualmente.");
        try
        {
            session?.Dispose();
        }
        finally
        {
            if (locked)
                Monitor.Exit(BrowserDatabase.Lock);
        }
    }

    /// <summary>
    /// Ejecuta la acción en el hilo de interfaz: desde otro hilo se reenvía con el despachador
    /// (sin esperar); sin aplicación WPF (pruebas) se ejecuta en el hilo que llama. La usan los
    /// suscriptores de eventos del núcleo que pueden dispararse desde hilos de fondo.
    /// </summary>
    internal void Post(Action action)
    {
        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action);
        else
            action();
    }

    /// <summary>Ids de las fotos que el escaneo ha añadido o cambiado, acumulados por lotes.</summary>
    private sealed class ScanChangeTracker
    {
        private readonly List<long> _ids = new();

        public IReadOnlyList<long> Ids
        {
            get
            {
                lock (_ids)
                    return _ids.ToArray();
            }
        }

        public void OnChanged(object? sender, IReadOnlyCollection<long> ids)
        {
            lock (_ids)
                _ids.AddRange(ids);
        }
    }
}

/// <summary>Avance de la precarga de teselas del mapa para la barra discreta del Mapa.</summary>
/// <param name="Error">Motivo por el que la precarga se detuvo sin poder guardar el mapa, o null.</param>
public sealed record MapPrefetchState(bool Running, int Done, int Total, string? Error = null);
