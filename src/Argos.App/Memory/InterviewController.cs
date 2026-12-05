using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.Core.Audio;
using Argos.Core.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Memory;

/// <summary>
/// Graba una entrevista de un tirón mientras se pasan fotos, anota en un diario la foto que se
/// muestra y, al parar, trocea y convierte a MP3 en segundo plano.
/// </summary>
public sealed partial class InterviewController : ObservableObject
{
    /// <summary>Cada cuánto se mira qué foto se muestra.</summary>
    public const int PhotoSampleMilliseconds = 100;

    /// <summary>Cada cuánto se actualiza el medidor de entrada (30 fps).</summary>
    public const int LevelIntervalMilliseconds = 33;

    /// <summary>Cada cuánto se vuelca el WAV a disco para sobrevivir a un corte de luz.</summary>
    public const int WavFlushMilliseconds = 5000;

    /// <summary>Tope del WAV: al llegar aquí se para sola para no pasar de 4 GB.</summary>
    public const long MaxWavBytes = 3_500_000_000L;

    /// <summary>Tiempo máximo que el cierre de la colección dedica a trocear lo grabado.</summary>
    public static readonly TimeSpan CloseProcessingTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Explicación cuando la pantalla activa no tiene una foto para la grabación.</summary>
    public const string NoPhotoToolTip =
        "En esta pantalla no hay una foto a la que asociar la grabación";

    /// <summary>Margen para que el troceado atienda la cancelación al cerrar.</summary>
    private static readonly TimeSpan CloseCancelGrace = TimeSpan.FromSeconds(2);

    private const string AudioFolderName = "audio";
    private const string GrabbingFolderName = "grabando";

    private readonly AppServices _services;
    private readonly InputLevelMeter _meter = new();
    private readonly Queue<float> _levelHistory = new();
    private readonly object _captureLock = new();
    private readonly object _journalLock = new();
    private readonly object _processingLock = new();
    private readonly List<CancellationTokenSource> _processingCancellations = new();
    private readonly HashSet<string> _processingWavs = new(StringComparer.OrdinalIgnoreCase);

    private IAudioSource? _source;
    private VoiceRecorder? _recorder;
    private string? _wavPath;
    private string? _journalPath;
    private CollectionSession? _captureSession;
    private DispatcherTimer? _photoTimer;
    private Timer? _levelTimer;
    private int _levelTimerBusy;
    private DateTime _startedLocal;
    private DateTime _startedUtc;
    private DateTime _lastFlushUtc;
    private long? _lastPhotoId;
    private bool _hasLastPhoto;
    private int _autoStopRequested;
    private bool _recovering;
    private bool _journalErrorNotified;
    private Task _processing = Task.CompletedTask;
    private volatile IReadOnlyList<InterviewPhotoEvent> _sessionPhotos = Array.Empty<InterviewPhotoEvent>();

    /// <summary>Crea el controlador sobre el estado compartido.</summary>
    public InterviewController(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Codificador alternativo para las pruebas; null usa LAME.</summary>
    internal IInterviewMp3Encoder? EncoderOverride { get; set; }

    /// <summary>Fuente de audio alternativa para las pruebas; null usa el micrófono.</summary>
    internal Func<IAudioSource>? SourceFactoryOverride { get; set; }

    /// <summary>
    /// Dice si la pantalla activa tiene una foto. Lo fija la ventana principal por pantalla;
    /// mientras se graba no se consulta: parar la captura siempre está permitido.
    /// </summary>
    internal Func<bool>? CanStartProvider { get; set; }

    /// <summary>Se puede empezar una entrevista aquí; grabando, siempre se puede parar.</summary>
    public bool CanStart => IsRecording || (CanStartProvider?.Invoke() ?? true);

    /// <summary>Onda de la grabación en curso; null cuando no se está grabando.</summary>
    public LiveWaveform? LiveWaveform
    {
        get
        {
            lock (_captureLock)
                return _recorder?.Live;
        }
    }

    /// <summary>Cambios de foto de la sesión, en orden; se sustituye entera al añadir uno.</summary>
    public IReadOnlyList<InterviewPhotoEvent> SessionPhotos => _sessionPhotos;

    /// <summary>Avisa en el hilo de interfaz de que cambió <see cref="SessionPhotos"/>.</summary>
    public event EventHandler? SessionPhotosChanged;

    /// <summary>Avisa de que cambió la pantalla y con ella si se puede empezar a grabar.</summary>
    internal void NotifyAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(AutomationName));
        NotifyStatus();
    }

    /// <summary>Avisa de que cambió algo que pinta la barra de estado.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Hay una captura en curso.</summary>
    [ObservableProperty]
    private bool isRecording;

    /// <summary>Se está troceando y convirtiendo una grabación terminada.</summary>
    [ObservableProperty]
    private bool isProcessing;

    /// <summary>Tiempo transcurrido de la grabación, «12:34» (con horas a partir de una hora).</summary>
    [ObservableProperty]
    private string elapsedText = "0:00";

    /// <summary>Nivel logarítmico suavizado para el ecualizador, de 0 a 1.</summary>
    [ObservableProperty]
    private float level;

    /// <summary>No llega sonido del micrófono desde hace 5 s.</summary>
    [ObservableProperty]
    private bool isSilent;

    /// <summary>Foto actual de la grabación para la barra de estado.</summary>
    [ObservableProperty]
    private string? currentPhotoRelPath;

    /// <summary>Progreso del troceado y la conversión, de 0 a 1.</summary>
    [ObservableProperty]
    private double processingProgress;

    /// <summary>Altura relativa de las cinco barras del ecualizador.</summary>
    [ObservableProperty]
    private IReadOnlyList<float> bars = new float[5];

    /// <summary>Texto del tooltip del botón de entrevista.</summary>
    public string ToolTipText => IsRecording
        ? IsSilent
            ? "No llega sonido del micrófono"
            : $"Grabando entrevista: {ElapsedText}. Clic para parar (Ctrl+R)"
        : CanStart ? "Entrevista (Ctrl+R)" : NoPhotoToolTip;

    /// <summary>Nombre accesible del botón de entrevista.</summary>
    public string AutomationName => IsRecording
        ? $"Grabando entrevista: {ElapsedText}. Clic para parar (Ctrl+R)"
        : CanStart ? "Empezar una entrevista (Ctrl+R)" : NoPhotoToolTip;

    /// <summary>Arranca o para la grabación según el estado.</summary>
    [RelayCommand]
    public async Task ToggleAsync()
    {
        if (IsRecording)
        {
            await StopAsync();
            return;
        }

        if (!CanStart)
        {
            _services.Dialogs.Toast(NoPhotoToolTip);
            return;
        }

        Start();
    }

    /// <summary>Detiene la captura, cierra el WAV y deja lo grabado para trocear.</summary>
    public async Task StopAsync(TimeSpan? processingTimeout = null, string? warning = null,
        CancellationToken cancellationToken = default)
    {
        VoiceRecorder? recorder;
        string? wavPath;
        string? journalPath;
        CollectionSession? session;

        lock (_captureLock)
        {
            recorder = _recorder;
            if (recorder is null)
                return;

            _recorder = null;
            wavPath = _wavPath;
            journalPath = _journalPath;
            session = _captureSession;
            _wavPath = null;
            _journalPath = null;
            _captureSession = null;
            StopTimers();
            Interlocked.Exchange(ref _autoStopRequested, 0);
        }

        // Se marca antes de soltar el estado de captura: la recuperación no debe recoger este WAV
        // mientras se está cerrando y a punto de procesarlo.
        if (wavPath is not null && journalPath is not null && session is not null)
        {
            lock (_processingLock)
                _processingWavs.Add(Path.GetFullPath(wavPath));
        }

        recorder.RecordingFailed -= OnRecordingFailed;
        long durationMs = 0;
        try
        {
            durationMs = (long)Math.Round(recorder.Stop().TotalMilliseconds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            durationMs = (long)Math.Round(recorder.Elapsed.TotalMilliseconds);
            warning ??= $"La captura se ha cortado: {ex.Message}. Se guardará lo grabado.";
            Trace.TraceWarning($"No se pudo cerrar la captura de la entrevista: {ex.Message}");
        }
        finally
        {
            try
            {
                recorder.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                warning ??= $"No se pudo liberar el micrófono: {ex.Message}. Se guardará lo grabado.";
                Trace.TraceWarning($"No se pudo liberar la captura de la entrevista: {ex.Message}");
            }

            _source = null;
        }

        if (journalPath is not null)
        {
            try
            {
                lock (_journalLock)
                    InterviewJournal.WriteStop(journalPath, durationMs);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No se pudo anotar el final de la entrevista: {ex.Message}");
                NotifyJournalFailureOnce();
            }
        }

        IsRecording = false;
        ElapsedText = "0:00";
        Level = 0;
        IsSilent = false;
        Bars = new float[5];
        CurrentPhotoRelPath = null;
        NotifyStatus();
        _services.Post(() => OnPropertyChanged(nameof(LiveWaveform)));

        if (warning is not null)
            _services.Dialogs.ShowError("La grabación se ha parado", warning);

        if (wavPath is null || journalPath is null || session is null)
            return;

        CancellationTokenSource? timeoutSource = null;
        CancellationToken token = cancellationToken;
        if (processingTimeout is TimeSpan timeout)
        {
            timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            token = timeoutSource.Token;
        }

        Task processing = ProcessAsync(session, wavPath, journalPath, recovery: false, token);
        if (processingTimeout is TimeSpan limit)
        {
            TimeSpan attempt = limit > CloseCancelGrace ? limit - CloseCancelGrace : limit;
            Task finished = await Task.WhenAny(processing, Task.Delay(attempt)).ConfigureAwait(false);
            if (finished != processing)
            {
                Trace.TraceWarning("La grabación no terminó de prepararse al cerrar; queda pendiente para la próxima apertura.");
                timeoutSource!.Cancel();
                await Task.WhenAny(processing, Task.Delay(CloseCancelGrace)).ConfigureAwait(false);
            }
        }
        else
        {
            await processing.ConfigureAwait(false);
        }

        timeoutSource?.Dispose();
    }

    /// <summary>
    /// Al cerrar la colección o Argos: para la captura y trata de trocear lo grabado dentro del
    /// tiempo corto del contrato; si no cabe, lo deja pendiente sin bloquear el cierre.
    /// </summary>
    public async Task StopForCollectionCloseAsync()
    {
        if (IsRecording)
        {
            await StopAsync(processingTimeout: CloseProcessingTimeout).ConfigureAwait(false);
            return;
        }

        // Un troceado ya en marcha se cancela: lo que no quepa queda pendiente para la próxima
        // apertura, nunca bloquea el cierre más allá del tiempo corto del contrato.
        CancelProcessing();
        Task processing;
        lock (_processingLock)
            processing = _processing;

        if (!processing.IsCompleted)
            await Task.WhenAny(processing, Task.Delay(CloseProcessingTimeout)).ConfigureAwait(false);
    }

    /// <summary>
    /// Procesa en segundo plano los pares WAV + diario que quedaron pendientes en una colección.
    /// No hace nada si ya hay una captura en marcha.
    /// </summary>
    public async Task RecoverPendingAsync(CollectionSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_recovering || IsRecording || !IsCurrentSession(session))
            return;

        _recovering = true;
        try
        {
            string directory = GrabbingDir(session);
            if (!Directory.Exists(directory))
                return;

            foreach (string wavPath in Directory.EnumerateFiles(directory, "*.wav").OrderBy(path => path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentSession(session))
                    return;

                string journalPath = Path.ChangeExtension(wavPath, ".jsonl");
                if (!File.Exists(journalPath))
                    continue;

                lock (_captureLock)
                {
                    if (string.Equals(wavPath, _wavPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                if (IsWavInProcess(wavPath))
                    continue;

                await ProcessAsync(session, wavPath, journalPath, recovery: true, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Trace.TraceWarning("La recuperación de entrevistas se canceló; queda pendiente para la próxima apertura.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudieron recuperar las grabaciones pendientes: {ex.Message}");
            _services.Dialogs.ShowError("No se han podido recuperar las grabaciones",
                $"{ex.Message}. Los ficheros siguen en «{GrabbingDir(session)}».");
        }
        finally
        {
            _recovering = false;
        }
    }

    private void Start()
    {
        CollectionSession? session = _services.Session;
        if (session is null)
        {
            _services.Dialogs.Toast("Abre una colección para grabar una entrevista.");
            return;
        }

        lock (_captureLock)
        {
            if (_recorder is not null)
                return;

            try
            {
                _source = (SourceFactoryOverride ?? AudioSources.DefaultMicrophone)();
                var recorder = new VoiceRecorder(_source);
                recorder.RecordingFailed += OnRecordingFailed;
                _recorder = recorder;
                _captureSession = session;
                _startedLocal = DateTime.Now;
                _startedUtc = DateTime.UtcNow;
                _lastFlushUtc = DateTime.UtcNow;
                _hasLastPhoto = false;
                _lastPhotoId = null;
                _journalErrorNotified = false;
                _meter.Update(0, TimeSpan.Zero);
                _levelHistory.Clear();

                string directory = GrabbingDir(session);
                Directory.CreateDirectory(directory);
                string stamp = _startedLocal.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                _wavPath = UniqueGrabbingPath(directory, stamp, ".wav");
                _journalPath = Path.ChangeExtension(_wavPath, ".jsonl");

                InterviewJournal.WriteStart(_journalPath,
                    _source.Format, new DateTimeOffset(_startedUtc));
                recorder.Start(_wavPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                CleanupFailedStart();
                _services.Dialogs.ShowError("No se ha podido empezar a grabar", ex.Message);
                return;
            }

            _sessionPhotos = Array.Empty<InterviewPhotoEvent>();
            IsRecording = true;
            ElapsedText = "0:00";
            Level = 0;
            IsSilent = false;
            Bars = new float[5];
            NotifyStatus();
            _services.Post(() => OnPropertyChanged(nameof(LiveWaveform)));
            CapturePhotoEvent(0);

            Dispatcher dispatcher = _services.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _photoTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(PhotoSampleMilliseconds),
            };
            _photoTimer.Tick += OnPhotoTimerTick;
            _photoTimer.Start();
            _levelTimer = new Timer(_ => UpdateLevel(), null, 0, LevelIntervalMilliseconds);
        }
    }

    private void OnPhotoTimerTick(object? sender, EventArgs e) => SamplePhoto();

    private void CleanupFailedStart()
    {
        VoiceRecorder? recorder = _recorder;
        _recorder = null;
        if (recorder is not null)
        {
            recorder.RecordingFailed -= OnRecordingFailed;
            try
            {
                recorder.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No se pudo liberar la captura fallida: {ex.Message}");
            }
        }

        _source = null;
        string? wavPath = _wavPath;
        string? journalPath = _journalPath;
        _wavPath = null;
        _journalPath = null;
        _captureSession = null;
        StopTimers();

        TryDelete(wavPath);
        TryDelete(journalPath);
    }

    internal void SamplePhoto()
    {
        try
        {
            if (!IsRecording)
                return;

            (long? photoId, string? relPath) = CurrentPhoto();
            long elapsedMs;
            lock (_captureLock)
            {
                if (_recorder is null)
                    return;

                if (_hasLastPhoto && photoId == _lastPhotoId)
                    return;

                _lastPhotoId = photoId;
                _hasLastPhoto = true;
                elapsedMs = (long)_recorder.Elapsed.TotalMilliseconds;
            }

            WritePhotoEvent(elapsedMs, photoId, relPath);
            CurrentPhotoRelPath = relPath;
            NotifyStatus();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudo muestrear la foto de la entrevista: {ex.Message}");
        }
    }

    private void CapturePhotoEvent(long elapsedMs)
    {
        (long? photoId, string? relPath) = CurrentPhoto();
        lock (_captureLock)
        {
            _hasLastPhoto = true;
            _lastPhotoId = photoId;
        }

        WritePhotoEvent(elapsedMs, photoId, relPath);
        _services.Post(() =>
        {
            CurrentPhotoRelPath = relPath;
            NotifyStatus();
        });
    }

    private void WritePhotoEvent(long elapsedMs, long? photoId, string? relPath)
    {
        string? journalPath = _journalPath;
        if (journalPath is null)
            return;

        // Escriben Start y el DispatcherTimer, ambos en el hilo de interfaz: la lista se sustituye
        // entera y el campo es volatile para que los lectores vean siempre la última versión.
        _sessionPhotos = new List<InterviewPhotoEvent>(_sessionPhotos)
        {
            new(elapsedMs, photoId, relPath),
        };
        _services.Post(() => SessionPhotosChanged?.Invoke(this, EventArgs.Empty));

        bool notify = false;
        lock (_journalLock)
        {
            try
            {
                InterviewJournal.WritePhoto(journalPath, elapsedMs, photoId, relPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No se pudo anotar la foto de la entrevista: {ex.Message}");
                if (!_journalErrorNotified)
                {
                    _journalErrorNotified = true;
                    notify = true;
                }
            }
        }

        if (notify)
        {
            _services.Post(() => _services.Dialogs.Toast(
                "No se pudo anotar la foto en el diario de la entrevista; la grabación continúa."));
        }
    }

    private void NotifyJournalFailureOnce()
    {
        lock (_journalLock)
        {
            if (_journalErrorNotified)
                return;
            _journalErrorNotified = true;
        }

        _services.Post(() => _services.Dialogs.Toast(
            "No se pudo escribir el diario de la entrevista; la grabación sigue a salvo."));
    }

    private void StopTimers()
    {
        Dispatcher? dispatcher = _services.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                _photoTimer?.Stop();
                _photoTimer = null;
            });
        }
        else
        {
            _photoTimer?.Stop();
            _photoTimer = null;
        }

        _levelTimer?.Dispose();
        _levelTimer = null;
    }

    private static void TryDelete(string? path)
    {
        if (path is null)
            return;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No se pudo borrar «{path}»: {ex.Message}");
        }
    }

    private void UpdateLevel()
    {
        // El temporizador de 33 ms puede solaparse si un volcado a disco tarda: sin reentradas.
        if (Interlocked.CompareExchange(ref _levelTimerBusy, 1, 0) != 0)
            return;

        try
        {
            UpdateLevelCore();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudo actualizar el nivel de la entrevista: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _levelTimerBusy, 0);
        }
    }

    private void UpdateLevelCore()
    {
        VoiceRecorder? recorder;
        lock (_captureLock)
            recorder = _recorder;

        if (recorder is null || !IsRecording)
            return;

        float rms = recorder.RmsLevel;
        TimeSpan elapsed = recorder.Elapsed;
        _meter.Update(rms, elapsed);
        float level = _meter.Level;
        bool silent = _meter.IsSilent;

        if (_levelHistory.Count >= 3)
            _levelHistory.Dequeue();
        _levelHistory.Enqueue(level);
        float[] history = _levelHistory.ToArray();
        float far = history.Length >= 3 ? history[^3] : level;
        float near = history.Length >= 2 ? history[^2] : level;
        var bars = new[] { far, near, level, near, far };

        if (DateTime.UtcNow - _lastFlushUtc >= TimeSpan.FromMilliseconds(WavFlushMilliseconds))
        {
            _lastFlushUtc = DateTime.UtcNow;
            try
            {
                recorder.Flush();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OnRecordingFailed(this, ex);
            }
        }

        _services.Post(() =>
        {
            if (!IsRecording)
                return;
            Level = level;
            IsSilent = silent;
            Bars = bars;
            ElapsedText = FormatElapsed(elapsed);
            NotifyStatus();
        });

        if (recorder.BytesWritten >= MaxWavBytes
            && Interlocked.Exchange(ref _autoStopRequested, 1) == 0)
        {
            _services.Post(() =>
            {
                if (!IsRecording)
                    return;
                // Primero se para y se cierra el WAV; el aviso lo muestra StopAsync ya sin grabar.
                _ = StopAsync(warning: "La entrevista ha llegado al tamaño máximo de un solo WAV. " +
                    "Se para ahora y se guarda lo grabado.");
            });
        }
    }

    private void OnRecordingFailed(object? sender, Exception exception)
    {
        if (!IsRecording)
            return;

        _services.Post(() =>
        {
            if (!IsRecording)
                return;
            _ = StopAsync(warning: $"La captura se ha cortado: {exception.Message}. Se guardará lo grabado.");
        });
    }

    private Task ProcessAsync(CollectionSession session, string wavPath, string journalPath, bool recovery,
        CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        string fullWavPath = Path.GetFullPath(wavPath);
        lock (_processingLock)
        {
            _processingCancellations.Add(source);
            _processingWavs.Add(fullWavPath);
        }

        Task tracked = TrackProcessingAsync(
            RunProcessAsync(session, wavPath, journalPath, recovery, source.Token), source, fullWavPath);
        lock (_processingLock)
            _processing = _processing.IsCompleted ? tracked : Task.WhenAll(_processing, tracked);
        return tracked;
    }

    private async Task TrackProcessingAsync(Task task, CancellationTokenSource source, string wavPath)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            lock (_processingLock)
            {
                _processingCancellations.Remove(source);
                _processingWavs.Remove(wavPath);
            }
            source.Dispose();
        }
    }

    private bool IsWavInProcess(string wavPath)
    {
        lock (_processingLock)
            return _processingWavs.Contains(Path.GetFullPath(wavPath));
    }

    private bool IsCurrentSession(CollectionSession session) => ReferenceEquals(_services.Session, session);

    private void CancelProcessing()
    {
        CancellationTokenSource[] pending;
        lock (_processingLock)
            pending = _processingCancellations.ToArray();

        foreach (CancellationTokenSource source in pending)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Terminó mientras se pedía la cancelación: ya está pendiente para la próxima apertura.
            }
        }
    }

    private async Task RunProcessAsync(CollectionSession session, string wavPath, string journalPath,
        bool recovery, CancellationToken cancellationToken)
    {
        _services.Post(() =>
        {
            IsProcessing = true;
            ProcessingProgress = 0;
            NotifyStatus();
        });

        CollectionSession? temporary = null;
        try
        {
            CollectionSession writable = session;
            if (session.ReadOnly)
            {
                temporary = await Task.Run(() => CollectionSession.Open(session.RootPath), cancellationToken)
                    .ConfigureAwait(false);
                if (temporary.ReadOnly)
                {
                    throw new InvalidOperationException(
                        temporary.ReadOnlyReason
                        ?? "la colección no se puede abrir para escribir en este momento");
                }
                writable = temporary;
            }

            var processor = new InterviewAudioProcessor(writable, EncoderOverride);
            var progress = new Progress<double>(value => _services.Post(() =>
            {
                ProcessingProgress = value;
                NotifyStatus();
            }));

            InterviewProcessingResult result = await Task.Run(
                () => processor.Process(wavPath, journalPath, progress, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            _services.Transcription?.Nudge();
            // Las notas nuevas se ven ya: micrófono en la miniatura (resumen de la rejilla) y en la
            // vista previa (reproductor de la foto); tarea 158.
            if (result.PhotoIds.Count > 0)
            {
                _services.AudioNotes?.NotifyAdded(result.PhotoIds);
                _services.RaisePhotosChanged(result.PhotoIds);
            }

            if (recovery)
            {
                string when = InterviewRecordingFiles.RecordingStart(wavPath)
                    .ToString("dd/MM 'a las' HH:mm", CultureInfo.InvariantCulture);
                int minutes = Math.Max(1, (int)Math.Round(result.DurationMs / 60000d));
                _services.Dialogs.Toast(
                    $"Recuperada una grabación interrumpida del {when} ({minutes} min).");
            }
            else
            {
                _services.Dialogs.Toast("Entrevista guardada");
            }
        }
        catch (OperationCanceledException)
        {
            Trace.TraceWarning("El troceado de la entrevista se canceló; queda pendiente para la próxima apertura.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se ha podido preparar la grabación", ex.Message);
        }
        finally
        {
            temporary?.Dispose();
            _services.Post(() =>
            {
                IsProcessing = false;
                ProcessingProgress = 0;
                NotifyStatus();
            });
        }
    }

    private (long? PhotoId, string? RelPath) CurrentPhoto()
    {
        long? photoId = _services.ViewerPhotoId ?? _services.CurrentPhotoProvider?.Invoke();
        if (photoId is not long id)
            return (null, null);

        string? relPath = _services.TryWithDatabase(s => s.Db.Catalog.GetPhoto(id)?.RelPath);
        return (id, relPath);
    }

    private static string GrabbingDir(CollectionSession session) =>
        Path.Combine(session.ArgosDir, AudioFolderName, GrabbingFolderName);

    private static string UniqueGrabbingPath(string directory, string stamp, string extension)
    {
        string first = Path.Combine(directory, stamp + extension);
        if (!File.Exists(first))
            return first;

        for (int number = 1; ; number++)
        {
            string candidate = Path.Combine(directory,
                stamp + "_bis" + (number == 1 ? string.Empty : number.ToString(CultureInfo.InvariantCulture)) + extension);
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        return $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:D2}";
    }

    private void NotifyStatus() => StatusChanged?.Invoke(this, EventArgs.Empty);

    partial void OnIsRecordingChanged(bool value) => NotifyStatus();

    partial void OnIsProcessingChanged(bool value) => NotifyStatus();

    partial void OnElapsedTextChanged(string value)
    {
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(AutomationName));
        NotifyStatus();
    }

    partial void OnIsSilentChanged(bool value) => OnPropertyChanged(nameof(ToolTipText));
}
