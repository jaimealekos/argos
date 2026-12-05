using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Engine.Protocol;

namespace Argos.Core.Analysis;

/// <summary>
/// Trabajo de análisis en segundo plano, pausable y reanudable, que recorre las fotos
/// de un ámbito con el motor: caras (detectar, recortar, huella) y contenido.
/// Las escrituras se serializan en un único consumidor y se confirman por lotes de 50 fotos.
/// </summary>
public sealed class AnalysisJob
{
    /// <summary>Número de fotos por lote confirmado y notificado en <see cref="PhotosAnalyzed"/>.</summary>
    private const int BatchSize = 50;

    /// <summary>Fotos usadas para estimar el tiempo restante.</summary>
    private const int AverageWindow = 50;

    /// <summary>Número máximo de fallos guardados en <see cref="Errors"/>.</summary>
    private const int MaxErrors = 100;

    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    private const string FacesTask = "faces";
    private const string ContentTask = "content";

    private readonly CollectionSession _session;
    private readonly EngineClient _engine;
    private readonly AnalysisOptions _options;

    private readonly object _sync = new();
    private readonly SemaphoreSlim _dbGate = new(1, 1);
    private readonly AsyncManualResetEvent _pauseEvent = new();
    private readonly Queue<double> _recent = new();
    private readonly List<string> _errors = new();

    private JobState _state = JobState.Idle;
    private CancellationTokenSource? _stopCts;
    private bool _stopRequested;
    private volatile TaskCompletionSource? _completion;
    private AnalysisProgress _progress;
    private DateTime _startedUtc = DateTime.UtcNow;
    private DateTime _lastRaisedUtc = DateTime.MinValue;
    private string? _current;
    private string? _notice;
    private string? _lastError;
    private int _total;
    private int _done;
    private int _skipped;
    private int _failed;
    private int _facesFound;

    /// <summary>Crea el trabajo sobre una sesión abierta y un cliente del motor.</summary>
    /// <exception cref="ArgumentNullException">Si <paramref name="session"/> o <paramref name="engine"/> son nulos.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <see cref="AnalysisOptions.Parallelism"/> es menor que 1.</exception>
    public AnalysisJob(CollectionSession session, EngineClient engine, AnalysisOptions? options = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? new AnalysisOptions();
        if (_options.Parallelism < 1)
            throw new ArgumentOutOfRangeException(nameof(options), _options.Parallelism, "Parallelism debe ser al menos 1.");

        _progress = new AnalysisProgress(0, 0, 0, 0, 0, TimeSpan.Zero, null, null);
    }

    /// <summary>Estado actual del trabajo.</summary>
    public JobState State
    {
        get
        {
            lock (_sync)
                return _state;
        }
    }

    /// <summary>Última instantánea de progreso.</summary>
    public AnalysisProgress Progress => _progress;

    /// <summary>Último fallo por foto, en formato «ruta: motivo», o null si no hubo.</summary>
    public string? LastError => Volatile.Read(ref _lastError);

    /// <summary>Fallos por foto guardados en esta ejecución, en formato «ruta: motivo».</summary>
    public IReadOnlyList<string> Errors
    {
        get
        {
            lock (_sync)
                return _errors.ToArray();
        }
    }

    /// <summary>Se dispara con cada avance, como mucho cuatro veces por segundo; el último estado siempre se emite.</summary>
    public event EventHandler<AnalysisProgress>? ProgressChanged;

    /// <summary>Ids de las fotos analizadas, por lotes de hasta 50.</summary>
    public event EventHandler<IReadOnlyCollection<long>>? PhotosAnalyzed;

    /// <summary>
    /// Analiza las fotos del ámbito con las tareas pedidas. <paramref name="folderRelPath"/>
    /// nulo significa toda la colección; si no, esa carpeta y sus subcarpetas.
    /// </summary>
    public Task RunAsync(string? folderRelPath, AnalysisTasks tasks, CancellationToken ct) =>
        RunCoreAsync(() => LoadFolderScope(folderRelPath), tasks, ct);

    /// <summary>Analiza solo las fotos indicadas, excluyendo las que ya no están en disco.</summary>
    public Task RunPhotosAsync(IReadOnlyCollection<long> photoIds, AnalysisTasks tasks, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        long[] ids = photoIds.Distinct().ToArray();
        return RunCoreAsync(() => LoadPhotoScope(ids), tasks, ct);
    }

    private async Task RunCoreAsync(Func<IReadOnlyList<Photo>> loadScope, AnalysisTasks tasks, CancellationToken ct)
    {
        lock (_sync)
        {
            if (_state is JobState.Running or JobState.Paused)
                throw new InvalidOperationException("Ya hay un análisis en curso.");
        }

        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "la colección se abrió en solo lectura");

        // Cancelación propia del trabajo: además del token del llamante, el cierre de la colección
        // puede pedir que pare y esperar a que termine su última escritura.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _stopCts = stop;
            _completion = completion;
            // Una parada pedida antes de empezar no se pierde: el trabajo nace cancelado.
            if (_stopRequested)
            {
                _stopRequested = false;
                stop.Cancel();
            }
        }

        CancellationToken token = stop.Token;
        BeginRun();

        JobState final = JobState.Completed;
        try
        {
            Plan plan = await CreatePlanAsync(loadScope, tasks, token).ConfigureAwait(false);
            if (plan.HasWork)
                await ExecutePlanAsync(plan, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            final = JobState.Cancelled;
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            final = JobState.Failed;
            RecordError("Análisis interrumpido: " + ex.Message);
            throw;
        }
        finally
        {
            EndRun(final);
            completion.TrySetResult();
            lock (_sync)
                _stopCts = null;
        }
    }

    /// <summary>
    /// Pide detener el análisis en curso; lo usa el cierre de la colección. Si el trabajo aún no ha
    /// empezado, la petición se recuerda y el próximo <see cref="RunAsync"/> termina cancelado.
    /// </summary>
    public void RequestStop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _stopCts;
            if (cts is null)
                _stopRequested = true;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // El trabajo terminó justo antes de pedirle que pare.
        }
    }

    /// <summary>Espera a que el trabajo en curso termine; si nunca empezó no hay nada que esperar y devuelve true.</summary>
    public bool WaitForStop(TimeSpan timeout)
    {
        TaskCompletionSource? completion = _completion;
        return completion is null || completion.Task.Wait(timeout);
    }

    /// <summary>Deja de enviar fotos nuevas y espera a las que ya están en vuelo.</summary>
    public void Pause()
    {
        lock (_sync)
        {
            if (_state != JobState.Running)
                return;
            _state = JobState.Paused;
        }

        _pauseEvent.Reset();
        UpdateProgress();
    }

    /// <summary>Reanuda un trabajo en pausa.</summary>
    public void Resume()
    {
        lock (_sync)
        {
            if (_state != JobState.Paused)
                return;
            _state = JobState.Running;
        }

        _pauseEvent.Set();
        UpdateProgress();
    }

    // ---------------------------------------------------------------- Preparación

    private async Task<Plan> CreatePlanAsync(Func<IReadOnlyList<Photo>> loadScope, AnalysisTasks tasks,
        CancellationToken ct)
    {
        EngineInfo info = await _engine.GetInfoAsync(ct).ConfigureAwait(false);

        bool doFaces = (tasks & AnalysisTasks.Faces) != 0;
        bool doContent = (tasks & AnalysisTasks.Content) != 0;
        if (doContent && info.ImageTextModelId is null)
        {
            doContent = false;
            _notice = "El motor no ofrece modelo de contenido; solo se analizan las caras.";
        }

        IReadOnlyList<Photo> photos;
        lock (CatalogGate.Lock)
            photos = loadScope();
        _total = photos.Count;
        UpdateProgress();

        return new Plan(photos, info.FaceModelId, info.ImageTextModelId, doFaces, doContent);
    }

    private IReadOnlyList<Photo> LoadFolderScope(string? folderRelPath)
    {
        if (string.IsNullOrWhiteSpace(folderRelPath))
            return _session.Db.Catalog.GetPhotos().Where(static p => !p.Missing).ToList();

        string normalized = RelPath.Normalize(folderRelPath);
        Folder? folder = _session.Db.Catalog.GetFolder(normalized);
        if (folder is null)
            return Array.Empty<Photo>();

        return _session.Db.Catalog.GetPhotosInFolder(folder.Id, recursive: true)
            .Where(static p => !p.Missing)
            .ToList();
    }

    private IReadOnlyList<Photo> LoadPhotoScope(IReadOnlyCollection<long> photoIds)
    {
        IReadOnlyDictionary<long, Photo> byId = _session.Db.Catalog.GetPhotosByIds(photoIds);
        var photos = new List<Photo>(byId.Count);
        foreach (long photoId in photoIds)
        {
            if (byId.TryGetValue(photoId, out Photo? photo) && !photo.Missing)
                photos.Add(photo);
        }
        return photos;
    }

    // ---------------------------------------------------------------- Ejecución

    private async Task ExecutePlanAsync(Plan plan, CancellationToken ct)
    {
        var results = Channel.CreateUnbounded<PhotoResult>(new UnboundedChannelOptions { SingleReader = true });
        var queue = new ConcurrentQueue<Photo>(plan.Photos);
        Task consumer = ConsumeAsync(results.Reader, plan.FaceModel);

        Exception? workersFailure = null;
        try
        {
            await Task.WhenAll(StartWorkers(queue, results.Writer, plan, ct)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            workersFailure = ex;
        }
        finally
        {
            results.Writer.TryComplete();
        }

        try
        {
            await consumer.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            RecordError("Escritura del análisis: " + ex.Message);
            if (workersFailure is null)
                throw;
        }

        if (workersFailure is not null)
            ExceptionDispatchInfo.Capture(workersFailure).Throw();
    }

    private Task[] StartWorkers(ConcurrentQueue<Photo> queue, ChannelWriter<PhotoResult> writer, Plan plan, CancellationToken ct)
    {
        var workers = new Task[_options.Parallelism];
        for (int i = 0; i < workers.Length; i++)
            workers[i] = Task.Run(() => WorkerAsync(queue, writer, plan, ct));
        return workers;
    }

    private async Task WorkerAsync(ConcurrentQueue<Photo> queue, ChannelWriter<PhotoResult> writer, Plan plan, CancellationToken ct)
    {
        while (true)
        {
            await _pauseEvent.WaitAsync(ct).ConfigureAwait(false);
            if (!queue.TryDequeue(out Photo? photo))
                return;

            _current = photo.RelPath;
            UpdateProgress();

            PhotoResult? result = await ProcessPhotoAsync(photo, plan, ct).ConfigureAwait(false);
            if (result is null)
                continue;

            RecordDuration(result.Duration.TotalSeconds);
            Interlocked.Increment(ref _done);
            Interlocked.Add(ref _facesFound, result.NewFaces.Count);
            UpdateProgress();
            await writer.WriteAsync(result, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<PhotoResult?> ProcessPhotoAsync(Photo photo, Plan plan, CancellationToken ct)
    {
        DateTime started = DateTime.UtcNow;
        string fullPath = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
        int orientation = photo.Orientation;

        IReadOnlyList<Face> existing;
        IReadOnlyDictionary<long, float[]> existingVectors;
        bool runFaces;
        bool runContent;

        await _dbGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (CatalogGate.Lock)
            {
                existing = plan.Faces ? _session.Db.Catalog.GetFacesForPhoto(photo.Id) : Array.Empty<Face>();
                long[] faceIds = existing.Select(static f => f.Id).ToArray();
                existingVectors = faceIds.Length > 0
                    ? _session.Vectors.GetFaceVectors(plan.FaceModel, faceIds)
                    : new Dictionary<long, float[]>();

                runFaces = plan.Faces && (_options.Reprocess ||
                    !_session.Db.Catalog.IsAnalyzed(photo.Id, FacesTask, plan.FaceModel, photo.ContentHash));
                runContent = plan.Content && plan.ContentModel is not null && (_options.Reprocess ||
                    !_session.Db.Catalog.IsAnalyzed(photo.Id, ContentTask, plan.ContentModel, photo.ContentHash));
            }
        }
        finally
        {
            _dbGate.Release();
        }

        if (!runFaces && !runContent)
        {
            Interlocked.Increment(ref _skipped);
            UpdateProgress();
            return null;
        }

        try
        {
            IReadOnlyList<DetectedFace> detected = Array.Empty<DetectedFace>();
            IReadOnlyList<EmbeddedFace> embedded = Array.Empty<EmbeddedFace>();
            List<Face> toEmbed = new();
            float[]? imageVector = null;

            if (runFaces)
            {
                toEmbed = existing.Where(f => !existingVectors.ContainsKey(f.Id)).ToList();
                if (toEmbed.Count > 0)
                {
                    List<WireRect> rects = toEmbed
                        .Select(static f => new WireRect(f.Rect.X, f.Rect.Y, f.Rect.W, f.Rect.H))
                        .ToList();
                    embedded = await _engine.EmbedFacesAsync(fullPath, orientation, rects, ct).ConfigureAwait(false);
                }

                detected = await _engine.DetectFacesAsync(fullPath, orientation, _options.MinFacePx, ct).ConfigureAwait(false);
            }

            if (runContent && plan.ContentModel is not null)
                imageVector = await _engine.ImageVectorAsync(fullPath, orientation, ct).ConfigureAwait(false);

            return BuildResult(photo, plan, started, existing, existingVectors, toEmbed, embedded, detected,
                imageVector, runFaces, runContent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not EngineUnavailableException and not OutOfMemoryException)
        {
            Interlocked.Increment(ref _failed);
            RecordError($"{photo.RelPath}: {ex.Message}");
            UpdateProgress();
            return null;
        }
    }

    private PhotoResult BuildResult(Photo photo, Plan plan, DateTime started, IReadOnlyList<Face> existing,
        IReadOnlyDictionary<long, float[]> existingVectors, List<Face> toEmbed, IReadOnlyList<EmbeddedFace> embedded,
        IReadOnlyList<DetectedFace> detected, float[]? imageVector, bool runFaces, bool runContent)
    {
        var result = new PhotoResult(photo.Id, photo.ContentHash, DateTime.UtcNow - started);

        if (runFaces)
        {
            var assigned = new HashSet<long>();
            for (int i = 0; i < toEmbed.Count && i < embedded.Count; i++)
            {
                EmbeddedFace item = embedded[i];
                if (item.Vector is null)
                    continue;
                result.FaceWrites.Add(new FaceVectorWrite(toEmbed[i].Id, item.Vector, item.Crop));
                assigned.Add(toEmbed[i].Id);
            }

            foreach (DetectedFace detection in detected)
            {
                if (detection.Score < _options.MinDetScore)
                    continue;
                if (detection.Crop is null || detection.Crop.Length == 0)
                    continue;
                if (FaceSharpness.Measure(detection.Crop) < _options.MinSharpness)
                    continue;

                var rect = new NormRect(detection.Rect.X, detection.Rect.Y, detection.Rect.W, detection.Rect.H);
                Face? match = existing.FirstOrDefault(f => f.Rect.IoU(rect) >= _options.MatchExistingIoU);
                if (match is not null)
                {
                    if (detection.Vector is not null && !assigned.Contains(match.Id) && !existingVectors.ContainsKey(match.Id))
                    {
                        result.FaceWrites.Add(new FaceVectorWrite(match.Id, detection.Vector, detection.Crop));
                        assigned.Add(match.Id);
                    }
                }
                else if (detection.Vector is not null)
                {
                    result.NewFaces.Add(new NewFaceWrite(rect, detection.Score, detection.Vector, detection.Crop));
                }
            }

            result.Marks.Add(new TaskMark(FacesTask, plan.FaceModel));
        }

        if (runContent && plan.ContentModel is not null && imageVector is not null)
        {
            result.ContentModel = plan.ContentModel;
            result.ImageVector = imageVector;
            result.Marks.Add(new TaskMark(ContentTask, plan.ContentModel));
        }

        return result;
    }

    // ---------------------------------------------------------------- Consumidor

    private async Task ConsumeAsync(ChannelReader<PhotoResult> reader, string faceModel)
    {
        var batch = new List<PhotoResult>(BatchSize);
        await foreach (PhotoResult result in reader.ReadAllAsync().ConfigureAwait(false))
        {
            batch.Add(result);
            if (batch.Count >= BatchSize)
            {
                await FlushAsync(batch, faceModel).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
            await FlushAsync(batch, faceModel).ConfigureAwait(false);
    }

    private async Task FlushAsync(List<PhotoResult> batch, string faceModel)
    {
        var faceVectorWrites = new List<(long FaceId, float[] Vector, byte[]? Crop)>();

        await _dbGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (CatalogGate.Lock)
            {
                // 1) Filas de caras, todavía sin marcar.
                _session.Db.Catalog.RunInTransaction(() =>
                {
                    foreach (PhotoResult result in batch)
                    {
                        foreach (NewFaceWrite face in result.NewFaces)
                        {
                            long faceId = _session.Db.Catalog.InsertFace(new NewFace(result.PhotoId, face.Rect, null,
                                FaceState.Unconfirmed, FaceSource.Detector, face.Score));
                            faceVectorWrites.Add((faceId, face.Vector, face.Crop));
                        }

                        foreach (FaceVectorWrite write in result.FaceWrites)
                            faceVectorWrites.Add((write.FaceId, write.Vector, write.Crop));
                    }
                });

                // 2) Vectores y recortes antes de las marcas: ninguna foto queda marcada sin huella.
                foreach ((long faceId, float[] vector, byte[]? crop) in faceVectorWrites)
                {
                    _session.Vectors.PutFaceVector(faceId, faceModel, vector);
                    if (crop is { Length: > 0 })
                        _session.FaceCrops.Put(faceId, crop);
                }

                foreach (PhotoResult result in batch)
                {
                    if (result.ImageVector is not null && result.ContentModel is not null)
                        _session.Vectors.PutImageVector(result.PhotoId, result.ContentModel, result.ImageVector);
                }

                // 3) Marcas de análisis.
                _session.Db.Catalog.RunInTransaction(() =>
                {
                    foreach (PhotoResult result in batch)
                    {
                        foreach (TaskMark mark in result.Marks)
                            _session.Db.Catalog.MarkAnalyzed(result.PhotoId, mark.Task, mark.ModelId, result.ContentHash);
                    }
                });
            }
        }
        finally
        {
            _dbGate.Release();
        }

        long[] ids = batch.Select(static r => r.PhotoId).ToArray();
        PhotosAnalyzed?.Invoke(this, ids);
    }

    // ---------------------------------------------------------------- Ciclo y progreso

    private void BeginRun()
    {
        lock (_sync)
        {
            _state = JobState.Running;
            _recent.Clear();
            _errors.Clear();
        }

        _startedUtc = DateTime.UtcNow;
        _total = _done = _skipped = _failed = _facesFound = 0;
        _current = null;
        _notice = null;
        Volatile.Write(ref _lastError, null);
        _pauseEvent.Set();
        UpdateProgress();
    }

    private void EndRun(JobState final)
    {
        _pauseEvent.Set();
        lock (_sync)
            _state = final;
        RaiseProgressFinal();
    }

    private void RecordDuration(double seconds)
    {
        lock (_sync)
        {
            _recent.Enqueue(seconds);
            while (_recent.Count > AverageWindow)
                _recent.Dequeue();
        }
    }

    private void RecordError(string message)
    {
        lock (_sync)
        {
            _errors.Add(message);
            if (_errors.Count > MaxErrors)
                _errors.RemoveAt(0);
        }

        Volatile.Write(ref _lastError, message);
    }

    private AnalysisProgress BuildProgress()
    {
        int done = Volatile.Read(ref _done);
        int skipped = Volatile.Read(ref _skipped);
        int failed = Volatile.Read(ref _failed);
        TimeSpan? remaining = null;

        lock (_sync)
        {
            if (_recent.Count > 0)
            {
                double average = 0;
                foreach (double seconds in _recent)
                    average += seconds;
                average /= _recent.Count;
                int pending = Math.Max(0, _total - done - skipped - failed);
                remaining = TimeSpan.FromSeconds(average * pending);
            }
        }

        return new AnalysisProgress(_total, done, skipped, failed, Volatile.Read(ref _facesFound),
            DateTime.UtcNow - _startedUtc, remaining, _notice ?? _current);
    }

    /// <summary>Refresca el progreso; el evento se emite como mucho cada <see cref="ProgressInterval"/>.</summary>
    private void UpdateProgress()
    {
        AnalysisProgress snapshot = BuildProgress();
        _progress = snapshot;

        bool raise;
        lock (_sync)
        {
            raise = DateTime.UtcNow - _lastRaisedUtc >= ProgressInterval;
            if (raise)
                _lastRaisedUtc = DateTime.UtcNow;
        }

        if (raise)
            ProgressChanged?.Invoke(this, snapshot);
    }

    /// <summary>Emite el último evento de estado sin aplicar el límite de frecuencia.</summary>
    private void RaiseProgressFinal()
    {
        AnalysisProgress snapshot = BuildProgress();
        _progress = snapshot;
        lock (_sync)
            _lastRaisedUtc = DateTime.UtcNow;
        ProgressChanged?.Invoke(this, snapshot);
    }

    // ---------------------------------------------------------------- Tipos internos

    private sealed record Plan(IReadOnlyList<Photo> Photos, string FaceModel, string? ContentModel, bool Faces, bool Content)
    {
        public bool HasWork => Photos.Count > 0 && (Faces || Content);
    }

    private sealed record TaskMark(string Task, string ModelId);

    private sealed record NewFaceWrite(NormRect Rect, double Score, float[] Vector, byte[]? Crop);

    private sealed record FaceVectorWrite(long FaceId, float[] Vector, byte[]? Crop);

    private sealed class PhotoResult
    {
        public PhotoResult(long photoId, string contentHash, TimeSpan duration)
        {
            PhotoId = photoId;
            ContentHash = contentHash;
            Duration = duration;
        }

        public long PhotoId { get; }

        public string ContentHash { get; }

        public TimeSpan Duration { get; }

        public List<NewFaceWrite> NewFaces { get; } = new();

        public List<FaceVectorWrite> FaceWrites { get; } = new();

        public List<TaskMark> Marks { get; } = new();

        public string? ContentModel { get; set; }

        public float[]? ImageVector { get; set; }
    }

    /// <summary>Evento asíncrono de pausa/reanudación, sin recuento de permisos que desborde.</summary>
    private sealed class AsyncManualResetEvent
    {
        private readonly object _lock = new();
        private TaskCompletionSource _source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _set = true;

        public void Set()
        {
            lock (_lock)
            {
                _set = true;
                _source.TrySetResult();
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                if (!_set)
                    return;
                _set = false;
                _source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public Task WaitAsync(CancellationToken ct)
        {
            lock (_lock)
                return _set ? Task.CompletedTask : _source.Task.WaitAsync(ct);
        }
    }
}
