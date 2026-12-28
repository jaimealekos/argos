using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Transcriber.Protocol;

namespace Argos.Core.Audio;

/// <summary>Proceso del transcriptor visto como flujos de texto; las pruebas inyectan uno falso.</summary>
internal interface ITranscriberProcess : IDisposable
{
    bool HasExited { get; }
    TextWriter Input { get; }
    TextReader Output { get; }
    TextReader Error { get; }
    void Kill();
}

/// <summary>Lanza <c>argos-transcriber.exe</c> sin ventana y con prioridad por debajo de lo normal.</summary>
internal sealed class ProcessTranscriberProcess : ITranscriberProcess
{
    private readonly Process _process;
    private readonly StreamWriter _input;

    public ProcessTranscriberProcess(TranscriberSettings settings)
    {
        var info = new ProcessStartInfo
        {
            FileName = settings.ResolvedExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(settings.ResolvedExecutablePath) ?? AppContext.BaseDirectory,
        };
        info.ArgumentList.Add("--model");
        info.ArgumentList.Add(settings.ResolvedModelPath);
        info.ArgumentList.Add("--vad");
        info.ArgumentList.Add(settings.ResolvedVadModelPath);

        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.Start();
        try
        {
            _process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // La prioridad es una preferencia: algunos equipos no permiten cambiarla.
            Trace.TraceWarning($"No se pudo bajar la prioridad del transcriptor: {ex.Message}");
        }

        _input = _process.StandardInput;
    }

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public TextWriter Input => _input;
    public TextReader Output => _process.StandardOutput;
    public TextReader Error => _process.StandardError;

    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudo cerrar el transcriptor: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _input.Dispose();
        _process.Dispose();
    }
}

/// <summary>El transcriptor no se pudo arrancar, murió o devolvió un error.</summary>
public sealed class TranscriberException : Exception
{
    /// <summary>Crea el error con el mensaje que se muestra al usuario.</summary>
    public TranscriberException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Modelo y dispositivo que anuncia el transcriptor.</summary>
public sealed record TranscriberInfo(string Model, string Device);

/// <summary>Cliente del proceso transcriptor: habla el protocolo de líneas JSON por stdin/stdout.</summary>
public sealed class TranscriberClient : IDisposable
{
    private sealed record PendingRequest(string Op,
        TaskCompletionSource<TranscriberResponse> Completion, Action<double>? Progress);

    private readonly TranscriberSettings _settings;
    private readonly Func<TranscriberSettings, ITranscriberProcess> _launcher;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly Dictionary<long, PendingRequest> _pending = new();
    private readonly Queue<string> _lastDiagnostics = new();

    private const int MaxDiagnostics = 20;

    private ITranscriberProcess? _process;
    private TranscriberInfo? _info;
    private long _nextId;
    private bool _disposed;

    /// <summary>Crea el cliente con el lanzador real del ejecutable.</summary>
    public TranscriberClient(TranscriberSettings settings)
        : this(settings, static value => new ProcessTranscriberProcess(value))
    {
    }

    /// <summary>Constructor interno para pruebas: permite inyectar un proceso falso.</summary>
    internal TranscriberClient(TranscriberSettings settings,
        Func<TranscriberSettings, ITranscriberProcess> launcher)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    }

    /// <summary>Líneas de diagnóstico del stderr del transcriptor.</summary>
    public event EventHandler<string>? Diagnostic;

    /// <summary>Verdadero si hay un proceso vivo.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _process is { HasExited: false };
        }
    }

    /// <summary>Pide información del modelo; la primera llamada carga el modelo y se cachea por proceso.</summary>
    public async Task<TranscriberInfo> GetInfoAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_info is not null)
                return _info;
        }

        TranscriberInfo info = await SendAsync(id => new InfoRequest(id), "info",
            response => response is InfoResponse value
                ? new TranscriberInfo(value.Model, value.Device)
                : throw Unexpected("info"), progress: null, ct, watchProgress: false).ConfigureAwait(false);

        lock (_lock)
            _info ??= info;
        return info;
    }

    /// <summary>Transcribe un fichero; el progreso va de 0 a 1.</summary>
    public Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(
        string path, IProgress<double>? progress, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return SendAsync<IReadOnlyList<TranscriptSegment>>(
            id => new TranscribeRequest(id, path, _settings.Language),
            "transcribe",
            response => response is TranscribedResponse transcribed
                ? transcribed.Segments
                    .Select(segment => new TranscriptSegment(segment.StartMs, segment.EndMs, segment.Text))
                    .ToArray()
                : throw Unexpected("transcribe"),
            value => progress?.Report(value),
            ct);
    }

    /// <summary>Cierra el proceso si sigue vivo.</summary>
    public void Dispose()
    {
        ITranscriberProcess? process;
        List<PendingRequest> pending = new();
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
            process = _process;
            _process = null;
            pending.AddRange(_pending.Values);
            _pending.Clear();
        }

        foreach (PendingRequest request in pending)
            request.Completion.TrySetException(new TranscriberException("El transcriptor se está cerrando."));

        if (process is not null)
        {
            process.Kill();
            process.Dispose();
        }

        _gate.Dispose();
    }

    private async Task<T> SendAsync<T>(
        Func<long, TranscriberRequest> build,
        string op,
        Func<TranscriberResponse, T> map,
        Action<double>? progress,
        CancellationToken ct,
        bool watchProgress = true)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            ITranscriberProcess process = EnsureRunning();
            long id = Interlocked.Increment(ref _nextId);
            var completion = new TaskCompletionSource<TranscriberResponse>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (watchProgress)
                watchdog.CancelAfter(_settings.NoProgressTimeout);

            void OnProgress(double value)
            {
                if (watchProgress)
                    watchdog.CancelAfter(_settings.NoProgressTimeout);
                progress?.Invoke(value);
            }

            lock (_lock)
                _pending[id] = new PendingRequest(op, completion, OnProgress);

            try
            {
                Write(process, build(id));
                while (true)
                {
                    TranscriberResponse response;
                    try
                    {
                        response = await completion.Task.WaitAsync(watchdog.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        RemovePending(id);
                        KillProcess(process);
                        throw new TimeoutException(BuildTimeoutMessage());
                    }

                    if (response is ErrorResponse error)
                        throw new TranscriberException(error.Message, null);

                    return map(response);
                }
            }
            catch (OperationCanceledException)
            {
                RemovePending(id);
                KillProcess(process);
                throw;
            }
            catch
            {
                RemovePending(id);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private ITranscriberProcess EnsureRunning()
    {
        lock (_lock)
        {
            ThrowIfDisposed();
            if (_process is { HasExited: false } alive)
                return alive;

            ITranscriberProcess process;
            try
            {
                process = _launcher(_settings);
            }
            catch (Win32Exception ex)
            {
                throw new TranscriberException(
                    $"No se encuentra el transcriptor «{_settings.ResolvedExecutablePath}»: {ex.Message}", ex);
            }

            _process = process;
            _ = Task.Run(() => ReadOutputAsync(process));
            _ = Task.Run(() => ReadErrorAsync(process));
            return process;
        }
    }

    private void Write(ITranscriberProcess process, TranscriberRequest request)
    {
        lock (_writeLock)
        {
            process.Input.WriteLine(TranscriberWireCodec.EncodeRequest(request));
            process.Input.Flush();
        }
    }

    private async Task ReadOutputAsync(ITranscriberProcess process)
    {
        try
        {
            while (true)
            {
                string? line = await process.Output.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                    break;
                if (line.Length == 0)
                    continue;

                HandleLine(process, line);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostic?.Invoke(this, $"lectura del transcriptor interrumpida: {ex.Message}");
        }
        finally
        {
            OnProcessEnded(process);
        }
    }

    private void HandleLine(ITranscriberProcess process, string line)
    {
        long id;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(line);
            if (!document.RootElement.TryGetProperty("id", out var idProperty) ||
                !idProperty.TryGetInt64(out id))
                return;
        }
        catch (System.Text.Json.JsonException)
        {
            Diagnostic?.Invoke(this, $"respuesta del transcriptor no válida: {line}");
            return;
        }

        PendingRequest? request;
        lock (_lock)
        {
            if (!_pending.TryGetValue(id, out request))
                return;
        }

        try
        {
            TranscriberResponse response = TranscriberWireCodec.DecodeResponse(line, request.Op);
            if (response is ProgressResponse update)
            {
                request.Progress?.Invoke(update.Progress);
                return;
            }

            lock (_lock)
                _pending.Remove(id);
            request.Completion.TrySetResult(response);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_lock)
                _pending.Remove(id);
            request.Completion.TrySetException(
                new TranscriberException($"Respuesta no válida del transcriptor: {ex.Message}", ex));
        }
    }

    private async Task ReadErrorAsync(ITranscriberProcess process)
    {
        try
        {
            while (true)
            {
                string? line = await process.Error.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                    break;
                StoreDiagnostic(line);
                Diagnostic?.Invoke(this, line);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostic?.Invoke(this, $"lectura de errores del transcriptor interrumpida: {ex.Message}");
        }
    }

    private void OnProcessEnded(ITranscriberProcess process)
    {
        List<PendingRequest> pending = new();
        lock (_lock)
        {
            if (!ReferenceEquals(_process, process))
                return;
            _process = null;
            pending.AddRange(_pending.Values);
            _pending.Clear();
        }

        process.Kill();
        process.Dispose();
        lock (_lock)
            _info = null;
        TranscriberException error = new(BuildDeathMessage("El proceso del transcriptor ha terminado inesperadamente."));
        foreach (PendingRequest request in pending)
            request.Completion.TrySetException(error);
    }

    private void KillProcess(ITranscriberProcess process)
    {
        List<PendingRequest> pending = new();
        lock (_lock)
        {
            if (!ReferenceEquals(_process, process))
                return;
            _process = null;
            pending.AddRange(_pending.Values);
            _pending.Clear();
        }

        process.Kill();
        process.Dispose();
        lock (_lock)
            _info = null;
        TranscriberException error = new(BuildDeathMessage("El proceso del transcriptor ha terminado inesperadamente."));
        foreach (PendingRequest request in pending)
            request.Completion.TrySetException(error);
    }

    private void RemovePending(long id)
    {
        lock (_lock)
            _pending.Remove(id);
    }

    private void StoreDiagnostic(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        lock (_lock)
        {
            _lastDiagnostics.Enqueue(line.Trim());
            while (_lastDiagnostics.Count > MaxDiagnostics)
                _lastDiagnostics.Dequeue();
        }
    }

    private string BuildDeathMessage(string message)
    {
        string detail;
        lock (_lock)
        {
            if (_lastDiagnostics.Count == 0)
                return message;
            detail = string.Join(" | ", _lastDiagnostics);
        }

        return $"{message} Últimas líneas del transcriptor: {detail}";
    }

    private string BuildTimeoutMessage()
    {
        string message = $"El transcriptor no responde en {_settings.NoProgressTimeout.TotalSeconds:0} s.";
        return BuildDeathMessage(message);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static TranscriberException Unexpected(string op) =>
        new($"El transcriptor respondió algo que no corresponde a «{op}».");
}
