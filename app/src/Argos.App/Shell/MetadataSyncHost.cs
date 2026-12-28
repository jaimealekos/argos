using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Metadata;
using Argos.Core.Storage;

namespace Argos.App.Shell;

/// <summary>Estado que la escritura de metadatos publica en la barra de estado.</summary>
public sealed record MetadataStatus(string Text, double? Progress, string? Tooltip);

/// <summary>
/// Ciclo de vida de ExifTool, <see cref="MetadataSync"/> y <see cref="GpsReader"/> durante una
/// sesión de colección: agrupa las ediciones (2 s), escribe en segundo plano y lee el GPS que falte.
/// En solo lectura no escribe ni lanza procesos.
/// </summary>
public sealed class MetadataSyncHost : IDisposable
{
    /// <summary>Aviso único cuando no hay ExifTool disponible.</summary>
    public const string MissingExifToolWarning =
        "No se encuentra ExifTool: los cambios se guardan en Argos pero no en las fotos. Indica su ruta en Ajustes.";

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ForceStopTimeout = TimeSpan.FromSeconds(2);
    /// <summary>Intervalo mínimo entre avisos de progreso en la barra de estado.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    private readonly CollectionSession _session;
    private readonly Func<string?>? _exifToolPath;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenSource _forceStop = new();

    private IExifTool? _exifTool;
    private bool _ownsExifTool;
    private MetadataSync? _sync;
    private GpsReader? _gps;
    private CancellationTokenSource? _debounce;
    private Task _debounceTask = Task.CompletedTask;
    private Task? _currentRun;
    private Task? _gpsTask;
    private MetadataStatus? _status;
    private bool _warningShown;
    private bool _disposed;

    /// <summary>
    /// Crea el coordinador. <paramref name="exifTool"/> se inyecta en las pruebas; en la aplicación
    /// se deja null y se busca con <paramref name="exifToolPath"/> la primera vez que hace falta.
    /// </summary>
    public MetadataSyncHost(CollectionSession session, IExifTool? exifTool,
        Func<string?>? exifToolPath = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _exifToolPath = exifToolPath;
        _delay = delay ?? Task.Delay;

        if (exifTool is not null)
        {
            _exifTool = exifTool;
            InitializeTools();
        }
    }

    /// <summary>Tiempo de agrupación de cambios antes de escribir.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Pruebas: impide que se descubra un ExifTool real en el equipo.</summary>
    internal bool DisableExifToolDiscovery { get; set; }

    /// <summary>Último estado publicado, o null si no hay nada que enseñar.</summary>
    public MetadataStatus? Status
    {
        get
        {
            lock (_gate)
                return _status;
        }
    }

    /// <summary>Se dispara con cada cambio de estado; puede llegar desde un hilo de fondo.</summary>
    public event EventHandler<MetadataStatus?>? StatusChanged;

    /// <summary>Hay un ExifTool que se puede usar en esta colección.</summary>
    public bool HasExifTool
    {
        get
        {
            if (_session.ReadOnly)
                return false;
            if (_exifTool is not null)
                return true;
            if (DisableExifToolDiscovery)
                return false;
            return ExifToolLocator.Find(_exifToolPath?.Invoke()) is not null;
        }
    }

    /// <summary>Aviso que debe enseñar el diálogo si no hay ExifTool; null si lo hay o en solo lectura.</summary>
    public string? Warning => _session.ReadOnly || HasExifTool ? null : MissingExifToolWarning;

    /// <summary>Arranca el ciclo: escribe lo pendiente al abrir la colección (agrupado).</summary>
    public void Start()
    {
        if (_session.ReadOnly || _disposed)
            return;

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return;
        }

        ScheduleSync();
    }

    /// <summary>Avisa de que hay ediciones pendientes; la escritura sale tras el tiempo de agrupación.</summary>
    public void NotifyPendingChanged()
    {
        if (_session.ReadOnly || _disposed)
            return;

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return;
        }

        ScheduleSync();
    }

    /// <summary>Busca de nuevo ExifTool (p. ej. tras indicar su ruta en Ajustes) y escribe lo pendiente.</summary>
    public void RefreshExifTool()
    {
        if (_session.ReadOnly || _disposed || _exifTool is not null)
            return;

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return;
        }

        ScheduleSync();
    }

    /// <summary>Escribe ahora las fotos pendientes, sin esperar la agrupación.</summary>
    public Task<SyncProgress?> RunOnceAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? debounce;
        lock (_gate)
        {
            debounce = _debounce;
            _debounce = null;
        }

        debounce?.Cancel();
        return StartRunAsync(ct);
    }

    /// <summary>
    /// Borra los grupos indicados de los ficheros y del catálogo, con respaldo previo. Una foto que
    /// falla no detiene las demás; la valoración la reescribe después la cola.
    /// </summary>
    public async Task<MetadataEraseSummary> EraseMetadataAsync(
        IReadOnlyCollection<long> photoIds, IReadOnlyCollection<MetadataGroup> groups,
        IProgress<MetadataEraseProgress>? progress, CancellationToken ct)
    {
        if (_session.ReadOnly || _disposed)
        {
            return new MetadataEraseSummary(Array.Empty<long>(), 0, photoIds.Count,
                "La colección está en solo lectura.");
        }

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return new MetadataEraseSummary(Array.Empty<long>(), 0, photoIds.Count, Warning);
        }

        // El cierre (_lifetime) para entre fotos; solo _forceStop corta una escritura en curso.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _forceStop.Token);
        await _runGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var eraser = new MetadataEraser(_session, _sync!);
            return await eraser.EraseAsync(photoIds, groups, progress, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _runGate.Release();
        }
    }

    /// <summary>Lee el GPS de las fotos que aún no se ha leído. Lo puede pedir la pantalla Mapa.</summary>
    public async Task<int> ReadPendingGpsAsync(IProgress<GpsProgress>? progress, CancellationToken ct)
    {
        if (_session.ReadOnly || _disposed)
            return 0;

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return 0;
        }

        try
        {
            return await _gps!.ReadPendingAsync(progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer el GPS de las fotos: {ex.Message}");
            SetStatus(new MetadataStatus("No se pudo leer la ubicación de las fotos", null, ex.Message));
            return 0;
        }
    }

    /// <summary>Pide la lectura de GPS pendiente en segundo plano si no hay otra en curso.</summary>
    public void RequestGpsRead()
    {
        if (_session.ReadOnly || _disposed)
            return;

        lock (_gate)
        {
            if (_gpsTask is { IsCompleted: false })
                return;
            // Task.Run: la lectura pide CatalogGate.Lock y no debe hacerlo con _gate tomado.
            _gpsTask = Task.Run(ReadGpsInBackgroundAsync);
        }
    }

    /// <summary>Espera a que terminen la agrupación, la tanda y la lectura de GPS en curso; lo usan las pruebas.</summary>
    internal async Task WaitForIdleAsync(TimeSpan timeout)
    {
        Task debounce;
        Task? run;
        Task? gps;
        lock (_gate)
        {
            debounce = _debounceTask;
            run = _currentRun;
            gps = _gpsTask;
        }

        Task all = Task.WhenAll(debounce, run ?? Task.CompletedTask, gps ?? Task.CompletedTask);
        await all.WaitAsync(timeout).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? debounce;
        Task? run;
        Task? gps;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            debounce = _debounce;
            _debounce = null;
            run = _currentRun;
            gps = _gpsTask;
        }

        debounce?.Cancel();
        _lifetime.Cancel();

        long started = Stopwatch.GetTimestamp();
        if (run is not null && !Wait(run, StopTimeout))
        {
            _forceStop.Cancel();
            Wait(run, ForceStopTimeout);
        }

        if (gps is not null)
            Wait(gps, Remaining(started, StopTimeout));

        if (_ownsExifTool && _exifTool is not null)
        {
            try
            {
                _exifTool.DisposeAsync().AsTask().Wait(ForceStopTimeout);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo cerrar ExifTool: {ex.Message}");
            }
        }

        _runGate.Dispose();
        _lifetime.Dispose();
        _forceStop.Dispose();
    }

    private void InitializeTools()
    {
        _sync = new MetadataSync(_session, _exifTool!, new MetadataBackup(_session, _exifTool!));
        _gps = new GpsReader(_session, _exifTool!);
    }

    private bool EnsureExifTool()
    {
        if (_session.ReadOnly || DisableExifToolDiscovery)
            return false;

        lock (_gate)
        {
            if (_exifTool is not null)
                return true;

            string? path = ExifToolLocator.Find(_exifToolPath?.Invoke());
            if (path is null)
                return false;

            _exifTool = new ExifToolProcess(path);
            _ownsExifTool = true;
            InitializeTools();
            _warningShown = false;
            return true;
        }
    }

    private void ScheduleSync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _debounce?.Cancel();
            _debounce = new CancellationTokenSource();
            CancellationToken token = _debounce.Token;
            _debounceTask = DebounceAsync(token);
        }
    }

    private async Task DebounceAsync(CancellationToken ct)
    {
        try
        {
            await _delay(Debounce, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            // El token de agrupación solo cancela la espera: la tanda vive hasta el cierre.
            await StartRunAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Una edición nueva canceló la agrupación anterior; la nueva tanda la sustituye.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportUnexpected(ex);
        }
    }

    private Task<SyncProgress?> StartRunAsync(CancellationToken ct)
    {
        Task<SyncProgress?> task = RunOnceCoreAsync(ct);
        lock (_gate)
            _currentRun = task;
        return task;
    }

    private async Task<SyncProgress?> RunOnceCoreAsync(CancellationToken ct)
    {
        if (_session.ReadOnly || _disposed)
            return null;

        if (!EnsureExifTool())
        {
            ShowWarningOnce();
            return null;
        }

        // El cierre (_lifetime) para entre fotos; solo _forceStop corta una escritura en curso.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _forceStop.Token);
        try
        {
            await _runGate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            int pending = _sync!.PendingCount();
            if (pending == 0)
            {
                SetStatus(null);
                return new SyncProgress(0, 0, 0);
            }

            SetStatus(new MetadataStatus($"Guardando datos en las fotos… 0 de {pending}", 0, null));
            long lastReport = 0;
            var progress = new InlineProgress<SyncProgress>(value =>
            {
                long now = Stopwatch.GetTimestamp();
                if (value.Done < value.Total && Stopwatch.GetElapsedTime(lastReport, now) < ProgressInterval)
                    return;
                lastReport = now;
                double fraction = value.Total > 0 ? (double)value.Done / value.Total : 1;
                SetStatus(new MetadataStatus(
                    $"Guardando datos en las fotos… {value.Done} de {value.Total}", fraction, null));
            });

            SyncProgress result = await _sync.RunOnceAsync(progress, linked.Token, _forceStop.Token).ConfigureAwait(false);
            if (result.Failed > 0)
            {
                string count = result.Failed == 1 ? "1 foto" : $"{result.Failed} fotos";
                SetStatus(new MetadataStatus($"{count} sin guardar en el fichero", null, ReadLastError()));
            }
            else
            {
                SetStatus(null);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportUnexpected(ex);
            return null;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private async Task ReadGpsInBackgroundAsync()
    {
        try
        {
            await ReadPendingGpsAsync(null, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cerrar la colección cancela la lectura pendiente.
        }
    }

    private void ShowWarningOnce()
    {
        lock (_gate)
        {
            if (_warningShown)
                return;
            _warningShown = true;
        }

        SetStatus(new MetadataStatus(MissingExifToolWarning, null, null));
    }

    private void ReportUnexpected(Exception exception)
    {
        Trace.TraceWarning($"Fallo al escribir los metadatos: {exception.Message}");
        SetStatus(new MetadataStatus("No se pudieron guardar los datos en las fotos", null, exception.Message));
    }

    private void SetStatus(MetadataStatus? status)
    {
        lock (_gate)
            _status = status;

        StatusChanged?.Invoke(this, status);
    }

    private string? ReadLastError()
    {
        try
        {
            lock (CatalogGate.Lock)
            {
                using var cmd = _session.Db.Catalog.Connection.CreateCommand();
                cmd.CommandText =
                    "SELECT last_error FROM metadata_dirty WHERE last_error IS NOT NULL ORDER BY since_utc DESC LIMIT 1;";
                return cmd.ExecuteScalar() as string;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer el último error de metadatos: {ex.Message}");
            return null;
        }
    }

    private static bool Wait(Task task, TimeSpan timeout)
    {
        try
        {
            return task.Wait(timeout);
        }
        catch (AggregateException ex)
        {
            Trace.TraceWarning($"Una tarea de metadatos terminó con error: {ex.GetBaseException().Message}");
            return true;
        }
    }

    private static TimeSpan Remaining(long started, TimeSpan total)
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        TimeSpan left = total - elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
