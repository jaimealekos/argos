using Argos.App.Audio;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Memory;
using Argos.Core.Analysis;
using Argos.Core.Audio;
using CoreAudioNotes = Argos.Core.Audio.AudioNotes;
using Argos.Core.Collections;
using Argos.Core.Settings;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Shell;

/// <summary>
/// ViewModel de la ventana principal: navegación entre pantallas, colección abierta, estado de
/// solo lectura, deshacer global y la barra de estado.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    /// <summary>Ritmo máximo de avisos de la barra de estado mientras el análisis avanza (unos 4/s).</summary>
    private static readonly TimeSpan StatusRefreshInterval = TimeSpan.FromMilliseconds(250);

    private readonly AppServices _services;
    private readonly Dictionary<Screen, INavigationStateSource> _sources = new();
    private UndoStack? _hookedUndo;
    private AnalysisJob? _hookedJob;
    private MetadataStatus? _metadataStatus;
    private CoreAudioNotes? _hookedAudioNotes;
    private ITranscriptionStatus? _hookedTranscription;
    private bool _hasAudioNotes;
    private DateTime _lastStatusRefreshUtc = DateTime.MinValue;
    private bool _restoring;
    private bool _isNegativesCollection;
    private Screen? _previousScreen;

    /// <summary>Crea el ViewModel de la ventana principal sobre el estado compartido.</summary>
    public ShellViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        current = services.Session is null ? Screen.Home : Screen.Browser;
        _isNegativesCollection = services.Session is { } session &&
                                 CollectionIdentity.ReadNegatives(session.RootPath);
        _previousScreen = current;
        _services.ActiveScreen = current;

        _services.SessionChanged += OnSessionChanged;
        _services.SettingsChanged += OnSettingsChanged;
        _services.CurrentJobChanged += OnCurrentJobChanged;
        _services.CurrentScanChanged += OnCurrentJobChanged;
        _services.MetadataStatusChanged += OnMetadataStatusChanged;
        _services.ScreenStatusChanged += OnScreenStatusChanged;
        _services.Interview.StatusChanged += OnInterviewStatusChanged;
        _services.Navigation.ScreenRequested += OnScreenRequested;
        _services.History.Changed += OnHistoryChanged;
        HookUndo();
        HookJob();
        HookAudioNotes();
        HookTranscription();
        _services.WhisperModel.StatusChanged += OnWhisperModelStatusChanged;

        // El paso inicial también cuenta: Atrás vuelve a él desde la primera navegación.
        _services.History.Push(CaptureCurrent());
    }

    /// <summary>Pantalla visible ahora mismo. Inicio si no hay sesión.</summary>
    [ObservableProperty]
    private Screen current;

    /// <summary>Grabación de entrevistas de la aplicación.</summary>
    public InterviewController Interview => _services.Interview;

    /// <summary>Historial de navegación con Atrás y Adelante.</summary>
    public NavigationHistory History => _services.History;

    /// <summary>Se puede retroceder en el historial.</summary>
    public bool CanGoBack => History.CanGoBack;

    /// <summary>Se puede avanzar en el historial.</summary>
    public bool CanGoForward => History.CanGoForward;

    /// <summary>Nombre de la colección abierta, o «Argos» en Inicio.</summary>
    public string CollectionName => _services.Session is { } session
        ? _services.SettingsStore.ResolveName(_services.Settings, session.RootPath)
        : "Argos";

    /// <summary>
    /// La colección abierta es de negativos (tarea 116): entonces se enseña la pestaña Negativos.
    /// La marca viaja en <c>_argos\collection.json</c>.
    /// </summary>
    public bool IsNegativesCollection => _isNegativesCollection;

    /// <summary>Modo organizar de los ajustes: muestra las herramientas de edición.</summary>
    public bool OrganizeMode => _services.Settings.OrganizeMode;

    /// <summary>Colecciones conocidas, para el menú de la barra superior.</summary>
    public IReadOnlyList<CollectionEntry> Collections => _services.Settings.Collections;

    /// <summary>
    /// Rejilla de la pantalla activa cuando su pestaña usa la rejilla (Carpetas o Línea temporal);
    /// la fija la ventana al cambiar de pantalla. Sirve para que la entrevista use la selección.
    /// </summary>
    internal PhotoGridViewModel? ActiveGrid { get; set; }

    /// <summary>La colección tiene alguna nota de audio o audio sin foto: se enseña su pestaña.</summary>
    public bool HasAudioNotes => _hasAudioNotes;

    /// <summary>La barra de estado está mostrando el progreso de la transcripción.</summary>
    public bool IsTranscriptionStatus
    {
        get
        {
            // Si la barra enseña la entrevista o un análisis, el clic no debe saltar a las notas.
            if (_services.Interview.IsRecording || _services.Interview.IsProcessing)
                return false;
            if (_services.CurrentJob is { State: JobState.Running or JobState.Paused })
                return false;

            TranscriptionProgress? transcription = _services.Transcription?.Current;
            return transcription is { Running: true } || transcription?.LastError is { Length: > 0 };
        }
    }

    /// <summary>
    /// La barra de estado muestra la descarga del modelo de voz o la falta del modelo con notas
    /// pendientes: el clic abre los Ajustes en la sección de transcripción.
    /// </summary>
    public bool IsWhisperStatus
    {
        get
        {
            WhisperModelState state = _services.WhisperModel.Status.State;
            if (state is WhisperModelState.Downloading or WhisperModelState.Verifying)
                return true;
            return _services.Transcription?.Current is { ModelMissing: true } && PendingNotes() != 0;
        }
    }

    /// <summary>Indica si la colección se abrió en solo lectura.</summary>
    public bool IsReadOnly => _services.Session?.ReadOnly ?? false;

    /// <summary>Motivo por el que la colección es de solo lectura, o null.</summary>
    public string? ReadOnlyReason => _services.Session?.ReadOnlyReason;

    /// <summary>Texto de progreso del análisis o del escaneo en curso, o null si no hay ninguno.</summary>
    public string? StatusText
    {
        get
        {
            InterviewController interview = _services.Interview;
            if (interview.IsRecording)
            {
                if (interview.CurrentPhotoRelPath is { } relPath)
                    return $"Grabando · {relPath}";
                string screen = ScreenName(_services.ActiveScreen);
                return screen.Length == 0 ? "Grabando · sin foto" : $"Grabando · sin foto (pantalla {screen})";
            }

            if (interview.IsProcessing)
                return $"Preparando grabación · {(int)Math.Round(interview.ProcessingProgress * 100)} %";

            WhisperModelStatus whisper = _services.WhisperModel.Status;
            if (whisper.State == WhisperModelState.Downloading)
                return WhisperModelText.StatusBar(whisper);
            if (whisper.State == WhisperModelState.Verifying)
                return WhisperModelText.Verifying;

            TranscriptionProgress? transcription = _services.Transcription?.Current;
            if (transcription is { ModelMissing: true })
            {
                int pending = PendingNotes();
                if (pending < 0)
                    return "No puedo leer las notas pendientes";
                if (pending > 0)
                    return WhisperModelText.MissingPending(pending);
            }

            if (transcription is { Running: true } && transcription.Total > 0)
            {
                int percent = (int)Math.Round(Math.Clamp(transcription.Fraction, 0, 1) * 100);
                string remaining = transcription.Remaining is { } left
                    ? $" · quedan unos {FormatRemaining(left)}"
                    : string.Empty;
                return $"Transcribiendo notas · {transcription.Done} de {transcription.Total} · {percent} %{remaining}";
            }

            if (transcription?.LastError is { Length: > 0 } error)
                return $"No puedo transcribir: {error}";

            AnalysisJob? job = _services.CurrentJob;
            if (job is not null && job.State is (JobState.Running or JobState.Paused) && job.Progress.Total > 0)
            {
                AnalysisProgress progress = job.Progress;
                // Mismo número «X de Y» y mismo tiempo restante que el panel de análisis.
                string remaining = AnalysisProgressText.Remaining(progress.Remaining) is { } left
                    ? $" · {left}"
                    : string.Empty;
                string verb = job.State == JobState.Paused ? "Búsqueda de caras en pausa" : "Buscando caras";
                return $"{verb} · {AnalysisProgressText.Count(progress)}{remaining}";
            }

            if (_services.CurrentScan is { FilesSeen: > 0 } scan)
            {
                // Durante el recorrido aún no se ha procesado ninguna foto; una vez que las
                // tandas escriben, el usuario ve cuántas van leídas de las vistas.
                return scan.FilesProcessed > 0
                    ? $"Leyendo fotos · {AnalysisProgressText.Number(scan.FilesProcessed)} de {AnalysisProgressText.Number(scan.FilesSeen)}"
                    : $"Buscando fotos · {AnalysisProgressText.Number(scan.FilesSeen)} vistas";
            }

            if (_metadataStatus is { } metadata)
                return metadata.Text;

            return _services.ScreenStatus;
        }
    }

    private void OnInterviewStatusChanged(object? sender, EventArgs e) => NotifyStatus();

    private void OnScreenStatusChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    private void OnMetadataStatusChanged(object? sender, EventArgs e)
    {
        _metadataStatus = _services.Metadata?.Status;
        NotifyStatus();
    }

    /// <summary>En Inicio no hay recuento de pantalla: se limpia la barra de estado.</summary>
    partial void OnCurrentChanged(Screen value)
    {
        // Al salir de Negativos se vacía la búsqueda de la página (propuesta 25).
        if (_previousScreen == Screen.Negatives && value != Screen.Negatives)
            _services.Negatives?.SendSearch(string.Empty);
        _previousScreen = value;
        _services.ActiveScreen = value;

        if (value == Screen.Home)
            _services.SetScreenStatus(null);

        // Restaurar un paso también fija «Current»: entonces no se apila un paso nuevo.
        if (!_restoring)
            History.Push(CaptureCurrent());
    }

    /// <summary>Progreso del análisis o del escaneo entre 0 y 1, o null si no hay ninguno.</summary>
    public double? StatusProgress
    {
        get
        {
            InterviewController interview = _services.Interview;
            if (interview.IsProcessing)
                return Math.Clamp(interview.ProcessingProgress, 0, 1);

            WhisperModelStatus whisper = _services.WhisperModel.Status;
            if (whisper.State == WhisperModelState.Downloading && whisper.BytesTotal > 0)
                return Math.Clamp((double)whisper.BytesDone / whisper.BytesTotal, 0, 1);
            if (whisper.State == WhisperModelState.Verifying)
                return 1;

            TranscriptionProgress? transcription = _services.Transcription?.Current;
            if (transcription is { Running: true } && transcription.Total > 0)
                return Math.Clamp(transcription.Fraction, 0, 1);

            AnalysisJob? job = _services.CurrentJob;
            if (job is not null && job.State is (JobState.Running or JobState.Paused) && job.Progress.Total > 0)
                return Math.Clamp((double)job.Progress.Done / job.Progress.Total, 0, 1);

            if (_services.CurrentScan is { FilesSeen: > 0 } scan)
                return Math.Clamp((double)scan.FilesProcessed / scan.FilesSeen, 0, 1);

            return _metadataStatus?.Progress;
        }
    }

    /// <summary>Texto del tooltip de la barra de estado: el último error de metadatos o de transcripción.</summary>
    public string? StatusTooltip => _services.Transcription?.Current.LastError ?? _metadataStatus?.Tooltip;

    /// <summary>Hay algo que mostrar en la barra de estado; si no, se oculta entera.</summary>
    public bool HasStatus => StatusText is not null || StatusProgress is not null;

    /// <summary>«Deshacer: Estrellas en 12 fotos», o null si no hay nada que deshacer.</summary>
    public string? UndoTooltip
    {
        get
        {
            string? description = _services.Session?.Db.Undo.UndoDescription;
            return description is null ? null : $"Deshacer: {description}";
        }
    }

    /// <summary>La vista abre el diálogo de ajustes.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>La vista abre la hoja de atajos.</summary>
    public event EventHandler? ShortcutsRequested;

    /// <summary>La vista enfoca la caja de búsqueda.</summary>
    public event EventHandler? FocusSearchRequested;

    [RelayCommand(CanExecute = nameof(CanNavigate))]
    private void Navigate(Screen screen) => Current = screen;

    private bool CanNavigate(Screen screen) => screen != Screen.Faces || OrganizeMode;

    /// <summary>Vuelve al paso anterior del historial y restaura su estado entero.</summary>
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => RestoreState(History.GoBack());

    /// <summary>Avanza al paso siguiente del historial y restaura su estado entero.</summary>
    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => RestoreState(History.GoForward());

    /// <summary>
    /// Registra la fuente de estado de una pantalla (la vista al montarla) o la retira con null.
    /// Sus navegaciones relevantes se apilan y su estado se restaura al ir Atrás o Adelante.
    /// </summary>
    public void RegisterSource(Screen screen, INavigationStateSource? source)
    {
        if (_sources.TryGetValue(screen, out INavigationStateSource? previous))
            previous.NavigationChanged -= OnSourceNavigationChanged;

        if (source is null)
        {
            _sources.Remove(screen);
            return;
        }

        _sources[screen] = source;
        source.NavigationChanged += OnSourceNavigationChanged;
    }

    /// <summary>Retira y desuscribe todas las fuentes; al cambiar de colección las vistas se rehacen.</summary>
    private void ClearSources()
    {
        foreach (INavigationStateSource source in _sources.Values)
            source.NavigationChanged -= OnSourceNavigationChanged;

        _sources.Clear();
    }

    private NavigationState CaptureCurrent() =>
        _sources.TryGetValue(Current, out INavigationStateSource? source)
            ? source.Capture()
            : new NavigationState { Screen = Current };

    private void OnSourceNavigationChanged(object? sender, EventArgs e)
    {
        if (_restoring)
            return;

        History.Push(CaptureCurrent());
    }

    private void RestoreState(NavigationState state)
    {
        // Mientras se restaura no se apila: si no, ir Atrás añadiría un paso y cortaría la rama.
        _restoring = true;
        try
        {
            Current = state.Screen;
            if (_sources.TryGetValue(state.Screen, out INavigationStateSource? source))
                source.Restore(state);
        }
        finally
        {
            _restoring = false;
        }
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        UndoStack? undo = _services.Session?.Db.Undo;
        if (undo is null)
            return;

        // Una nota con debounce aún sin escribir se vuelca antes: así el deshacer la incluye.
        _services.RequestFlush();
        string? description = undo.UndoDescription;
        // Mismo cerrojo que la escritura de notas: no se deshace con una nota a medio guardar.
        if (!_services.TryWithDatabase(session => session.Db.Undo.Undo()))
            return;
        // Los disparadores ya marcaron las fotos; falta programar su escritura en el fichero.
        _services.Metadata?.NotifyPendingChanged();

        if (description is not null)
            _services.Dialogs.Toast(description, "Rehacer", () => RedoCommand.Execute(null));
    }

    private bool CanUndo() => _services.Session?.Db.Undo.CanUndo ?? false;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        UndoStack? undo = _services.Session?.Db.Undo;
        if (undo is null)
            return;

        string? description = undo.RedoDescription;
        if (!_services.TryWithDatabase(session => session.Db.Undo.Redo()))
            return;
        _services.Metadata?.NotifyPendingChanged();
        if (description is not null)
            _services.Dialogs.Toast(description, "Deshacer", () => UndoCommand.Execute(null));
    }

    private bool CanRedo() => _services.Session?.Db.Undo.CanRedo ?? false;

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Vuelve a Inicio cerrando la colección abierta; al cerrarse, Current pasa a Home.</summary>
    [RelayCommand(CanExecute = nameof(CanGoHome))]
    private Task GoHomeAsync() => _services.CloseCollectionAsync();

    private bool CanGoHome() => _services.Session is not null;

    /// <summary>Abre otra colección desde el menú de la barra superior.</summary>
    [RelayCommand]
    private Task OpenCollectionAsync(string path) => _services.OpenCollectionAsync(path);

    [RelayCommand]
    private void ShowShortcuts() => ShortcutsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void FocusSearch() => FocusSearchRequested?.Invoke(this, EventArgs.Empty);

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        HookUndo();
        HookAudioNotes();
        HookTranscription();
        // La rejilla de la colección anterior ya no vale para la entrevista.
        ActiveGrid = null;
        // Cambiar de colección tira historial y fuentes: los pasos viejos no valen en la nueva y
        // las vistas se rehacen, así que las fuentes anteriores quedarían suscritas sin dueño.
        _services.History.Clear();
        ClearSources();

        // La vista nueva aún no está montada: se fija la pantalla sin capturar la colección vieja.
        _restoring = true;
        try
        {
            Current = _services.Session is null ? Screen.Home : Screen.Browser;
        }
        finally
        {
            _restoring = false;
        }

        History.Push(CaptureCurrent());
        _metadataStatus = _services.Metadata?.Status;
        OnPropertyChanged(nameof(CollectionName));
        RefreshNegativesCollection();
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(ReadOnlyReason));
        OnPropertyChanged(nameof(UndoTooltip));
        NotifyStatus();
        NavigateCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        GoHomeCommand.NotifyCanExecuteChanged();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(OrganizeMode));
        // El nombre de la colección abierta y la lista del desplegable salen de settings.json:
        // renombrar desde Inicio debe verse en la barra sin reabrir la colección.
        OnPropertyChanged(nameof(CollectionName));
        RefreshNegativesCollection();
        OnPropertyChanged(nameof(Collections));
        NavigateCommand.NotifyCanExecuteChanged();

        // Quitar la marca con la pestaña abierta no puede dejar una pantalla que ya no existe.
        // Sin sesión (cerrando la colección, tarea 135) no se va a Carpetas: SessionChanged lleva a Inicio.
        if (!IsNegativesCollection && Current == Screen.Negatives && _services.Session is not null)
            Current = Screen.Browser;
    }

    /// <summary>Relee la marca de colección de negativos solo al abrir/cambiar la sesión o los ajustes.</summary>
    private void RefreshNegativesCollection()
    {
        bool value = _services.Session is { } session && CollectionIdentity.ReadNegatives(session.RootPath);
        if (value == _isNegativesCollection)
            return;

        _isNegativesCollection = value;
        OnPropertyChanged(nameof(IsNegativesCollection));
    }

    private void OnScreenRequested(object? sender, Screen screen)
    {
        if (_services.Session is null)
            return;
        if (screen == Screen.Faces && !OrganizeMode)
        {
            // Sin Modo organizar no hay pantalla Caras: se descarta la petición para que no se
            // aplique al volver a ella con el modo activado.
            _services.Navigation.TakePendingFaces();
            return;
        }

        if (screen == Current)
        {
            // La pantalla ya está montada: no cambia «Current» y nadie recrearía la vista, así que
            // se avisa igualmente para que la vista viva consuma su petición pendiente.
            OnPropertyChanged(nameof(Current));
            return;
        }

        Current = screen;
    }

    private void OnCurrentJobChanged(object? sender, EventArgs e)
    {
        HookJob();
        NotifyStatus();
    }

    /// <summary>Sigue el progreso del trabajo en curso; al cambiar de trabajo se suelta el anterior.</summary>
    private void HookJob()
    {
        AnalysisJob? job = _services.CurrentJob;
        if (ReferenceEquals(job, _hookedJob))
            return;

        if (_hookedJob is not null)
            _hookedJob.ProgressChanged -= OnJobProgress;

        _hookedJob = job;
        _lastStatusRefreshUtc = DateTime.MinValue;
        if (job is not null)
            job.ProgressChanged += OnJobProgress;
    }

    private void OnJobProgress(object? sender, AnalysisProgress progress)
    {
        // El progreso lo informa el hilo del análisis: la barra se toca en el de interfaz.
        _services.Post(() =>
        {
            AnalysisJob? job = _services.CurrentJob;
            if (job is null || !ReferenceEquals(sender, job))
                return;

            // Ya hay un aviso de CurrentJobChanged al empezar y al terminar; aquí se limita el
            // ritmo del avance normal a unos 4/s (el trabajo ya emite como mucho a ese ritmo).
            DateTime now = DateTime.UtcNow;
            if (job.State == JobState.Running && now - _lastStatusRefreshUtc < StatusRefreshInterval)
                return;

            _lastStatusRefreshUtc = now;
            NotifyStatus();
        });
    }

    private void NotifyStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusProgress));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(StatusTooltip));
        OnPropertyChanged(nameof(IsTranscriptionStatus));
        OnPropertyChanged(nameof(IsWhisperStatus));
    }

    private static string ScreenName(Screen? screen) => screen switch
    {
        Screen.Home => "Inicio",
        Screen.Browser => "Carpetas",
        Screen.People => "Personas",
        Screen.Timeline => "Línea temporal",
        Screen.Faces => "Caras",
        Screen.Map => "Mapa",
        Screen.Negatives => "Negativos",
        Screen.AudioNotes => "Notas de audio",
        _ => string.Empty,
    };

    private static string FormatRemaining(TimeSpan remaining)
    {
        int minutes = Math.Max(1, (int)Math.Round(remaining.TotalMinutes, MidpointRounding.AwayFromZero));
        if (minutes < 60)
            return $"{minutes} min";
        int hours = minutes / 60;
        int rest = minutes % 60;
        return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }

    /// <summary>Sigue las notas de la colección para enseñar o esconder su pestaña.</summary>
    private void HookAudioNotes()
    {
        if (_hookedAudioNotes is not null)
            _hookedAudioNotes.Changed -= OnAudioNotesChanged;

        _hookedAudioNotes = _services.AudioNotes;
        if (_hookedAudioNotes is not null)
            _hookedAudioNotes.Changed += OnAudioNotesChanged;
        RefreshAudioNotesPresence();
    }

    private void OnAudioNotesChanged(object? sender, AudioNotesChangedEventArgs e) => RefreshAudioNotesPresence();

    /// <summary>
    /// Lee fuera del hilo de interfaz si hay notas o audios sin foto. Es solo la visibilidad de la
    /// pestaña: mientras tanto se mantiene lo que había.
    /// </summary>
    private void RefreshAudioNotesPresence()
    {
        CoreAudioNotes? notes = _hookedAudioNotes;
        if (notes is null)
        {
            SetAudioNotesPresence(false);
            return;
        }

        _ = Task.Run(() =>
        {
            bool has;
            try
            {
                has = notes.Stats().Notes > 0 || notes.Orphans().Count > 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Un fallo leyendo las notas no debe apagar la pestaña ni pisar su estado actual.
                System.Diagnostics.Trace.TraceWarning(
                    $"No se pudo comprobar si hay notas de audio: {ex.Message}");
                return;
            }

            _services.Post(() => SetAudioNotesPresence(has));
        });
    }

    private void SetAudioNotesPresence(bool value)
    {
        if (_hasAudioNotes == value)
            return;

        _hasAudioNotes = value;
        OnPropertyChanged(nameof(HasAudioNotes));
        if (!value && Current == Screen.AudioNotes && _services.Session is not null)
            Current = Screen.Browser;
    }

    private void HookTranscription()
    {
        if (_hookedTranscription is not null)
            _hookedTranscription.Changed -= OnTranscriptionChanged;

        _hookedTranscription = _services.TranscriptionStatus;
        if (_hookedTranscription is not null)
            _hookedTranscription.Changed += OnTranscriptionChanged;
        NotifyStatus();
    }

    private void OnTranscriptionChanged(object? sender, EventArgs e) => _services.Post(NotifyStatus);

    private void OnWhisperModelStatusChanged(object? sender, WhisperModelStatus status) =>
        _services.Post(NotifyStatus);

    /// <summary>
    /// Notas que esperan transcripción; se consulta solo cuando falta el modelo. Devuelve -1 si la
    /// base no se puede leer, para que la barra lo diga en vez de fingir que no hay pendientes.
    /// </summary>
    private int PendingNotes()
    {
        try
        {
            return _services.AudioNotes?.Stats().Pending ?? 0;
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            System.Diagnostics.Trace.TraceWarning(
                $"No se pudo contar las notas pendientes de transcribir: {ex.Message}");
            return -1;
        }
        catch (ReadOnlyCatalogException ex)
        {
            System.Diagnostics.Trace.TraceWarning(
                $"No se pudo contar las notas pendientes de transcribir: {ex.Message}");
            return -1;
        }
    }

    private void HookUndo()
    {
        if (_hookedUndo is not null)
            _hookedUndo.Changed -= OnUndoChanged;

        _hookedUndo = _services.Session?.Db.Undo;
        if (_hookedUndo is not null)
            _hookedUndo.Changed += OnUndoChanged;
    }

    private void OnUndoChanged(object? sender, EventArgs e)
    {
        // El deshacer puede empujarse desde un hilo de fondo (p. ej. cambiar el retrato): los
        // comandos y las propiedades enlazadas solo se pueden tocar en el hilo de interfaz.
        _services.Post(() =>
        {
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(UndoTooltip));
        });
    }
}
