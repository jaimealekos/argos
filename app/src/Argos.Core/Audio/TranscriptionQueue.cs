using System.Diagnostics;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;

namespace Argos.Core.Audio;

/// <summary>Estado de la cola de transcripción, para la interfaz.</summary>
public sealed record TranscriptionProgress(int Done, int Total, double Fraction, long? CurrentRecordingId,
    string? CurrentLabel, TimeSpan? Remaining, bool Running, string? LastError, bool ModelMissing);

/// <summary>
/// Transcribe en segundo plano las notas pendientes de una colección, una a una y reanudable:
/// el resultado solo se escribe al terminar cada nota.
/// </summary>
public sealed class TranscriptionQueue : IAsyncDisposable
{
    private const double MinimumProcessedSeconds = 30;
    private const int ProgressEventsPerSecond = 4;

    private readonly CollectionSession _source;
    private readonly TranscriberSettings _settings;
    private readonly Func<string?> _modelPath;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _stateLock = new();
    private readonly object _progressLock = new();

    private CollectionSession? _writable;
    private bool _ownsWritable;
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private TranscriberClient? _client;
    private TranscriptionProgress _current = new(0, 0, 0, null, null, null, false, null, false);
    private double? _currentNoteFraction;
    private DateTime _lastProgressEventUtc;
    private bool _stopRequested;
    private bool _disposed;

    /// <summary>Crea la cola sobre la colección abierta, los ajustes y el proveedor del modelo instalado.</summary>
    public TranscriptionQueue(CollectionSession session, TranscriberSettings settings, Func<string?> modelPath)
    {
        _source = session ?? throw new ArgumentNullException(nameof(session));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _modelPath = modelPath ?? throw new ArgumentNullException(nameof(modelPath));
    }

    /// <summary>Lanzador del proceso; las pruebas inyectan uno falso.</summary>
    internal Func<TranscriberSettings, ITranscriberProcess>? ProcessFactory { get; set; }

    /// <summary>Se dispara con el progreso, como mucho cuatro veces por segundo.</summary>
    public event EventHandler<TranscriptionProgress>? ProgressChanged;

    /// <summary>Se dispara con el id de cada nota terminada.</summary>
    public event EventHandler<long>? RecordingTranscribed;

    /// <summary>Fracción de la nota en curso, o null si no hay ninguna.</summary>
    public double? CurrentNoteFraction
    {
        get
        {
            lock (_stateLock)
                return _currentNoteFraction;
        }
    }

    /// <summary>Estado actual de la cola.</summary>
    public TranscriptionProgress Current
    {
        get
        {
            lock (_stateLock)
                return _current;
        }
    }

    /// <summary>Arranca en segundo plano si hay pendientes. Es idempotente.</summary>
    public void Start()
    {
        TranscriptionProgress current;
        lock (_stateLock)
        {
            if (_disposed || _loop is { IsCompleted: false })
                return;

            _stopRequested = false;
            _current = _current with { LastError = null, ModelMissing = false };
            if (!HasPendingLocked())
                return;
            if (!EnsureWritableSessionLocked())
                return;

            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            _current = _current with { Running = true };
            _loop = Task.Run(() => RunAsync(_stop.Token));
            current = _current;
        }

        Publish(current);
    }

    /// <summary>Avisa de que hay notas nuevas o que una fallida pasó a pendiente.</summary>
    public void Nudge()
    {
        _wake.Release();
        Start();
    }

    /// <summary>Cancela la nota en curso (queda pendiente) y cierra el proceso; espera como mucho 2 s.</summary>
    public async Task StopAsync()
    {
        Task? loop;
        lock (_stateLock)
        {
            loop = _loop;
            if (loop is null)
            {
                DisposeClientLocked();
                _current = _current with { Running = false, CurrentRecordingId = null, CurrentLabel = null };
                Publish(_current, force: true);
                return;
            }

            _stopRequested = true;
            _stop?.Cancel();
        }

        try
        {
            await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // El proceso nativo no siempre se puede interrumpir: se mata y la nota sigue pendiente.
            lock (_stateLock)
                DisposeClientLocked();
        }
        catch (OperationCanceledException)
        {
            // La propia cola ya terminó.
        }

        _current = _current with { Running = false, CurrentRecordingId = null, CurrentLabel = null };
        Publish(_current, force: true);
    }

    /// <summary>Devuelve una nota fallida a pendiente y vuelve a arrancar si hace falta.</summary>
    public void Retry(long recordingId)
    {
        lock (CatalogGate.Lock)
        {
            Recording? recording = Session.Db.Catalog.GetRecording(recordingId);
            if (recording?.TranscriptState != TranscriptState.Failed)
                return;
            Session.Db.Catalog.SetTranscriptPending(recordingId);
        }

        Nudge();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await StopAsync().ConfigureAwait(false);
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            DisposeClientLocked();
            _stop?.Dispose();
            _stop = null;
        }

        if (_ownsWritable)
            _writable?.Dispose();
        _wake.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!CheckAvailability())
                    return;

                IReadOnlyList<Recording> pending = ReadPending();
                if (pending.Count == 0)
                {
                    Publish(_current with
                    {
                        Fraction = _current.Total == 0 ? 0 : 1,
                        CurrentRecordingId = null,
                        CurrentLabel = null,
                        Running = false,
                    }, force: true);

                    bool woken;
                    try
                    {
                        woken = await _wake.WaitAsync(_settings.IdleShutdown, stop).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (!woken)
                        return;
                    continue;
                }

                await ProcessBatchAsync(pending, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Parada limpia: la nota en curso sigue pendiente.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetError(ex.Message);
        }
        finally
        {
            bool restart;
            TranscriptionProgress current;
            lock (_stateLock)
            {
                DisposeClientLocked();
                _loop = null;
                _currentNoteFraction = null;
                _current = _current with { Running = false, CurrentRecordingId = null, CurrentLabel = null };
                restart = !stop.IsCancellationRequested && !_stopRequested && !_disposed &&
                    _current.LastError is null && !_current.ModelMissing && HasPendingLocked();
                current = _current;
            }

            Publish(current, force: true);
            if (restart)
                Start();
        }
    }

    private async Task ProcessBatchAsync(IReadOnlyList<Recording> batch, CancellationToken stop)
    {
        long totalMs = batch.Sum(recording => Math.Max(0, recording.DurationMs));
        if (totalMs <= 0)
            totalMs = batch.Count;

        long processedMs = 0;
        var done = 0;
        DateTime startedUtc = DateTime.UtcNow;

        foreach (Recording recording in batch)
        {
            stop.ThrowIfCancellationRequested();

            Recording? current = ReadRecording(recording.Id);
            if (current is null)
            {
                done++;
                continue;
            }

            string path = Path.Combine(Session.AudioDir, current.FileName);
            if (!File.Exists(path) || current.DurationMs <= 0)
            {
                MarkFailed(current.Id, string.IsNullOrWhiteSpace(current.FileName)
                    ? "La nota no tiene fichero de audio."
                    : $"No se encuentra el audio «{current.FileName}» o no tiene duración. " +
                      "Puede que se haya movido o borrado.");
                done++;
                continue;
            }

            CurrentRecording(current, totalMs, processedMs, done, batch.Count, startedUtc, 0);
            bool completed = await TranscribeNoteAsync(current, path, stop,
                fraction => CurrentRecording(current, totalMs, processedMs, done, batch.Count, startedUtc,
                    fraction)).ConfigureAwait(false);
            done++;
            if (completed)
            {
                processedMs += Math.Max(0, current.DurationMs);
                RecordingTranscribed?.Invoke(this, current.Id);
            }

            CurrentRecording(null, totalMs, processedMs, done, batch.Count, startedUtc, 0);
        }
    }

    private async Task<bool> TranscribeNoteAsync(Recording recording, string path, CancellationToken stop,
        Action<double> report)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                TranscriberClient client = GetClient();
                await client.GetInfoAsync(stop).ConfigureAwait(false);
                IReadOnlyList<TranscriptSegment> segments =
                    await client.TranscribeAsync(path, new Progress(report), stop).ConfigureAwait(false);

                stop.ThrowIfCancellationRequested();
                string text = string.Join(" ", segments.Select(segment => segment.Text));
                TranscriptState state = segments.Count == 0 ? TranscriptState.NoSpeech : TranscriptState.Done;
                string model = _modelPath() ?? _settings.ResolvedModelPath;
                lock (CatalogGate.Lock)
                {
                    Session.Db.Catalog.SetTranscriptResult(recording.Id, state,
                        string.IsNullOrWhiteSpace(text) ? null : text,
                        Path.GetFileNameWithoutExtension(model),
                        segments);
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is TimeoutException or TranscriberException or IOException)
            {
                RestartClient();
                if (attempt == 0)
                    continue;

                MarkFailed(recording.Id, ex.Message);
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkFailed(recording.Id, ex.Message);
                return false;
            }
        }

        return false;
    }

    private TranscriberClient GetClient()
    {
        TranscriberSettings settings = EffectiveSettings();
        lock (_stateLock)
        {
            return _client ??= ProcessFactory is null
                ? new TranscriberClient(settings)
                : new TranscriberClient(settings, ProcessFactory);
        }
    }

    /// <summary>Los ajustes con la ruta del modelo que devuelve el proveedor en este momento.</summary>
    private TranscriberSettings EffectiveSettings()
    {
        string? model = _modelPath();
        return string.IsNullOrWhiteSpace(model) ? _settings : _settings with { ModelPath = model };
    }

    private void RestartClient()
    {
        lock (_stateLock)
            DisposeClientLocked();
    }

    private void DisposeClientLocked()
    {
        _client?.Dispose();
        _client = null;
    }

    private bool CheckAvailability()
    {
        string? model = _modelPath();
        if (string.IsNullOrWhiteSpace(model) || !File.Exists(model))
        {
            // Sin modelo las notas siguen pendientes: se instala y Start() retoma la cola.
            SetModelMissing();
            return false;
        }

        if (File.Exists(_settings.ResolvedExecutablePath) &&
            File.Exists(_settings.ResolvedVadModelPath))
            return true;

        SetError("Falta el ejecutable de transcripción o el modelo de voz en models\\whisper. " +
            "Vuelve a instalar Argos.");
        return false;
    }

    private void SetModelMissing()
    {
        TranscriptionProgress progress;
        lock (_stateLock)
        {
            _currentNoteFraction = null;
            _current = _current with
            {
                ModelMissing = true,
                LastError = null,
                Running = false,
                CurrentRecordingId = null,
                CurrentLabel = null,
            };
            progress = _current;
        }

        Publish(progress, force: true);
    }

    private void MarkFailed(long recordingId, string message)
    {
        try
        {
            lock (CatalogGate.Lock)
            {
                if (Session.Db.Catalog.GetRecording(recordingId) is null)
                    return;
                Session.Db.Catalog.SetTranscriptFailure(recordingId, message);
            }
        }
        catch (ReadOnlyCatalogException ex)
        {
            SetError(ex.Message);
        }
    }

    private IReadOnlyList<Recording> ReadPending()
    {
        lock (CatalogGate.Lock)
            return Session.Db.Catalog.GetPendingTranscriptions();
    }

    private Recording? ReadRecording(long id)
    {
        lock (CatalogGate.Lock)
            return Session.Db.Catalog.GetRecording(id);
    }

    private bool HasPendingLocked()
    {
        lock (CatalogGate.Lock)
            return Session.Db.Catalog.GetPendingTranscriptions().Count > 0;
    }

    private bool EnsureWritableSessionLocked()
    {
        if (SessionReadOnly() is false)
            return true;

        if (_writable is not null)
            return true;

        try
        {
            CollectionSession writable = CollectionSession.Open(_source.RootPath);
            if (writable.ReadOnly)
            {
                writable.Dispose();
                SetError(writable.ReadOnlyReason
                    ?? "La colección está abierta en solo lectura; no se puede transcribir nada.");
                return false;
            }

            _writable = writable;
            _ownsWritable = true;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetError($"No se puede escribir la transcripción en la colección: {ex.Message}");
            return false;
        }
    }

    private bool SessionReadOnly() => _writable is null && _source.ReadOnly;

    private CollectionSession Session => _writable ?? _source;

    private void CurrentRecording(Recording? recording, long totalMs, long processedMs, int done, int total,
        DateTime startedUtc, double fraction)
    {
        long currentMs = recording is null ? 0 : (long)(Math.Clamp(fraction, 0, 1) * Math.Max(0, recording.DurationMs));
        long doneMs = Math.Min(totalMs, processedMs + currentMs);
        double overall = totalMs <= 0 ? 0 : Math.Clamp((double)doneMs / totalMs, 0, 1);

        TimeSpan? remaining = null;
        double elapsedSeconds = (DateTime.UtcNow - startedUtc).TotalSeconds;
        double processedSeconds = doneMs / 1000.0;
        if (processedSeconds >= MinimumProcessedSeconds && elapsedSeconds > 0)
        {
            double speed = processedSeconds / elapsedSeconds;
            if (speed > 0)
                remaining = TimeSpan.FromSeconds(Math.Max(0, (totalMs - doneMs) / 1000.0 / speed));
        }

        double? noteFraction = recording is null ? null : Math.Clamp(fraction, 0, 1);
        TranscriptionProgress current;
        lock (_stateLock)
        {
            _currentNoteFraction = noteFraction;
            current = _current;
        }

        var progress = new TranscriptionProgress(
            done,
            total,
            done == total && total > 0 ? 1 : overall,
            recording?.Id,
            recording is null ? null : LabelOf(recording),
            remaining,
            Running: true,
            LastError: current.LastError,
            ModelMissing: current.ModelMissing);

        Publish(progress);
    }

    private static string LabelOf(Recording recording) =>
        string.IsNullOrWhiteSpace(recording.Title)
            ? Path.GetFileNameWithoutExtension(recording.FileName)
            : recording.Title;

    private void SetError(string message)
    {
        TranscriptionProgress progress;
        lock (_stateLock)
        {
            _current = _current with { LastError = message, Running = false, ModelMissing = false };
            progress = _current;
        }

        Publish(progress, force: true);
    }

    private void Publish(TranscriptionProgress progress, bool force = false)
    {
        DateTime now = DateTime.UtcNow;
        bool raise;
        lock (_progressLock)
        {
            lock (_stateLock)
                _current = progress;

            raise = force || (now - _lastProgressEventUtc).TotalMilliseconds >= 1000.0 / ProgressEventsPerSecond;
            if (raise)
                _lastProgressEventUtc = now;
        }

        if (raise)
            ProgressChanged?.Invoke(this, progress);
    }

    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
