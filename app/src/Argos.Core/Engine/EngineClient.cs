using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Argos.Core.Settings;
using Argos.Engine.Protocol;

namespace Argos.Core.Engine;

/// <summary>
/// Cliente del motor de reconocimiento. Lanza <c>argos-engine.exe</c> bajo demanda y
/// ofrece a Core una API asíncrona sobre el protocolo, con reinicio automático si el
/// motor falla (una petición fallida por caída se reintenta una sola vez).
/// </summary>
public sealed class EngineClient : IAsyncDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan CrashWindow = TimeSpan.FromSeconds(60);
    private const int MaxCrashes = 3;
    private const int ShutdownWaitMs = 3000;

    private readonly EngineOptions _options;
    private readonly Func<EngineOptions, IEngineProcess> _launcher;
    private readonly TimeSpan _requestTimeout;
    private readonly SemaphoreSlim _gate;
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly Dictionary<long, PendingRequest> _pending = new();
    private readonly Queue<DateTime> _crashTimes = new();

    private IEngineProcess? _process;
    private long _nextId;
    private EngineInfo? _info;
    private bool _permanentFailure;
    private string? _permanentReason;
    private bool _shuttingDown;
    private bool _disposed;

    public EngineClient(EngineOptions options)
        : this(options, static o => new ProcessEngineProcess(o))
    {
    }

    /// <summary>Constructor interno para pruebas: permite inyectar un proceso real o simulado.</summary>
    internal EngineClient(EngineOptions options, Func<EngineOptions, IEngineProcess> launcher)
    {
        _options = options;
        _launcher = launcher;
        _requestTimeout = options.RequestTimeout ?? DefaultRequestTimeout;
        if (_requestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout debe ser positivo.");
        }

        if (options.MaxInFlight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxInFlight debe ser al menos 1.");
        }

        _gate = new SemaphoreSlim(options.MaxInFlight, options.MaxInFlight);
    }

    /// <summary>Líneas de stderr del motor (diagnóstico).</summary>
    public event EventHandler<string>? Diagnostic;

    /// <summary>Verdadero si hay un proceso del motor en marcha.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _process is { HasExited: false };
            }
        }
    }

    /// <summary>Identificador del proceso del motor en marcha, o null. Solo para pruebas.</summary>
    internal int? ProcessId
    {
        get
        {
            lock (_lock)
            {
                return _process is { HasExited: false } process ? process.ProcessId : null;
            }
        }
    }

    /// <summary>Rutas por defecto junto a Argos.exe (<see cref="AppContext.BaseDirectory"/>).</summary>
    public static EngineOptions DefaultOptions(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var baseDir = AppContext.BaseDirectory;
        var executable = string.IsNullOrWhiteSpace(settings.EnginePath)
            ? Path.Combine(baseDir, "argos-engine.exe")
            : settings.EnginePath;
        var models = string.IsNullOrWhiteSpace(settings.ModelsPath)
            ? Path.Combine(baseDir, "models")
            : settings.ModelsPath;
        return new EngineOptions(executable, models);
    }

    /// <summary>Arranca el motor si no está vivo y devuelve su información. Cachea la respuesta.</summary>
    public async Task<EngineInfo> GetInfoAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            ThrowIfDisposed();
            if (_info is not null)
            {
                return _info;
            }
        }

        var info = await SendAsync(
            id => new InfoRequest(id),
            "info",
            response => response is InfoResponse i
                ? new EngineInfo(i.FaceModelId, i.ImageTextModelId, i.Device)
                : throw Unexpected("info"),
            ct).ConfigureAwait(false);

        lock (_lock)
        {
            _info ??= info;
            return _info;
        }
    }

    public Task<IReadOnlyList<DetectedFace>> DetectFacesAsync(string path, int orientation, int minFacePx, CancellationToken ct = default)
        => SendAsync(
            id => new FacesRequest(id, path, orientation, minFacePx),
            "faces",
            response => response is FacesResponse f ? f.Faces : throw Unexpected("faces"),
            ct);

    public Task<IReadOnlyList<EmbeddedFace>> EmbedFacesAsync(string path, int orientation, IReadOnlyList<WireRect> rects, CancellationToken ct = default)
        => SendAsync(
            id => new EmbedFacesRequest(id, path, orientation, rects),
            "embedFaces",
            response => response is EmbedFacesResponse e ? e.Items : throw Unexpected("embedFaces"),
            ct);

    public Task<float[]> ImageVectorAsync(string path, int orientation, CancellationToken ct = default)
        => SendAsync(
            id => new ImageVectorRequest(id, path, orientation),
            "imageVector",
            response => response is VectorResponse v ? v.Vector : throw Unexpected("imageVector"),
            ct);

    public Task<float[]> TextVectorAsync(string text, CancellationToken ct = default)
        => SendAsync(
            id => new TextVectorRequest(id, text),
            "textVector",
            response => response is VectorResponse v ? v.Vector : throw Unexpected("textVector"),
            ct);

    /// <summary>Envía <c>shutdown</c>, espera 3 s y mata el proceso si sigue vivo.</summary>
    public async ValueTask DisposeAsync()
    {
        IEngineProcess? process;
        List<TaskCompletionSource<EngineResponse>> pending = new();
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shuttingDown = true;
            process = _process;
            _process = null;
            foreach (var request in _pending.Values)
            {
                pending.Add(request.Completion);
            }

            _pending.Clear();
        }

        var exception = new EngineUnavailableException(BuildMessage("el cliente se está cerrando"));
        foreach (var completion in pending)
        {
            completion.TrySetException(exception);
        }

        if (process is not null)
        {
            await Task.Run(() => StopProcess(process)).ConfigureAwait(false);
        }
    }

    private async Task<T> SendAsync<T>(
        Func<long, EngineRequest> build,
        string op,
        Func<EngineResponse, T> map,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                ThrowIfPermanent();
                var process = EnsureRunning();

                var id = Interlocked.Increment(ref _nextId);
                var completion = new TaskCompletionSource<EngineResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_lock)
                {
                    _pending[id] = new PendingRequest(op, completion);
                }

                try
                {
                    WriteRequest(process, build(id));
                    var response = await completion.Task.WaitAsync(_requestTimeout, ct).ConfigureAwait(false);
                    if (response is ErrorResponse error)
                    {
                        throw new EngineRequestException(error.Message);
                    }

                    return map(response);
                }
                catch (OperationCanceledException)
                {
                    lock (_lock)
                    {
                        _pending.Remove(id);
                    }

                    throw;
                }
                catch (TimeoutException)
                {
                    var reason = $"no responde en {_requestTimeout.TotalSeconds:0.#} s";
                    lock (_lock)
                    {
                        _pending.Remove(id);
                    }

                    CrashProcess(process, reason);
                    if (attempt == 0 && !IsPermanent && !IsDisposed)
                    {
                        continue;
                    }

                    throw new EngineUnavailableException(BuildMessage(reason));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    const string reason = "ha dejado de responder";
                    CrashProcess(process, reason);
                    if (attempt == 0 && !IsPermanent && !IsDisposed)
                    {
                        continue;
                    }

                    throw new EngineUnavailableException(BuildMessage(reason));
                }
                catch (EngineUnavailableException)
                {
                    if (attempt == 0 && !IsPermanent && !IsDisposed)
                    {
                        continue;
                    }

                    throw;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private IEngineProcess EnsureRunning()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                throw new EngineUnavailableException(BuildMessage("el cliente se está cerrando"));
            }

            ThrowIfPermanentLocked();

            if (_process is { HasExited: false } alive)
            {
                return alive;
            }

            var process = StartProcess();
            _process = process;
            _ = Task.Run(() => ReadStdoutAsync(process));
            _ = Task.Run(() => ReadStderrAsync(process));
            return process;
        }
    }

    private IEngineProcess StartProcess()
    {
        try
        {
            return _launcher(_options);
        }
        catch (Win32Exception ex)
        {
            throw new EngineUnavailableException(BuildMessage(
                $"no se encuentra el ejecutable '{_options.ExecutablePath}' ({ex.Message})"));
        }
    }

    private void WriteRequest(IEngineProcess process, EngineRequest request)
    {
        // StreamWriter de stdin no es seguro entre hilos: serializa las escrituras.
        lock (_writeLock)
        {
            process.Input.WriteLine(WireCodec.EncodeRequest(request));
            process.Input.Flush();
        }
    }

    private async Task ReadStdoutAsync(IEngineProcess process)
    {
        try
        {
            while (true)
            {
                var line = await process.Output.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length > 0)
                {
                    HandleResponseLine(line);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostic?.Invoke(this, $"lectura de stdout del motor interrumpida: {ex.Message}");
        }
        finally
        {
            OnProcessEnded(process);
        }
    }

    private async Task ReadStderrAsync(IEngineProcess process)
    {
        try
        {
            while (true)
            {
                var line = await process.Error.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                Diagnostic?.Invoke(this, line);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostic?.Invoke(this, $"lectura de stderr del motor interrumpida: {ex.Message}");
        }
    }

    private void HandleResponseLine(string line)
    {
        long id;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Diagnostic?.Invoke(this, $"respuesta del motor no válida (no es un objeto JSON): {line}");
                return;
            }

            if (!root.TryGetProperty("id", out var idProperty) || !idProperty.TryGetInt64(out id))
            {
                Diagnostic?.Invoke(this, $"respuesta del motor no válida (sin 'id'): {line}");
                return;
            }
        }
        catch (JsonException)
        {
            Diagnostic?.Invoke(this, $"respuesta del motor no válida (no es JSON): {line}");
            return;
        }

        TaskCompletionSource<EngineResponse> completion;
        string op;
        lock (_lock)
        {
            if (!_pending.Remove(id, out var request))
            {
                return;
            }

            op = request.Op;
            completion = request.Completion;
        }

        try
        {
            completion.TrySetResult(WireCodec.DecodeResponse(line, op));
        }
        catch (ProtocolException ex)
        {
            completion.TrySetException(new EngineUnavailableException(
                BuildMessage($"respuesta no válida del motor: {ex.Message}")));
        }
    }

    private void OnProcessEnded(IEngineProcess process)
    {
        List<TaskCompletionSource<EngineResponse>> pending = new();
        lock (_lock)
        {
            if (!ReferenceEquals(_process, process))
            {
                return;
            }

            _process = null;
            foreach (var request in _pending.Values)
            {
                pending.Add(request.Completion);
            }

            _pending.Clear();
            if (!_shuttingDown && !_disposed)
            {
                RegisterCrashLocked();
            }
        }

        KillAndDispose(process);

        var exception = new EngineUnavailableException(
            BuildMessage("el proceso del motor ha terminado inesperadamente"));
        foreach (var completion in pending)
        {
            completion.TrySetException(exception);
        }
    }

    private void CrashProcess(IEngineProcess process, string reason)
    {
        List<TaskCompletionSource<EngineResponse>> pending = new();
        lock (_lock)
        {
            if (!ReferenceEquals(_process, process))
            {
                return;
            }

            _process = null;
            foreach (var request in _pending.Values)
            {
                pending.Add(request.Completion);
            }

            _pending.Clear();
            if (!_shuttingDown && !_disposed)
            {
                RegisterCrashLocked();
            }
        }

        KillAndDispose(process);

        var exception = new EngineUnavailableException(BuildMessage(reason));
        foreach (var completion in pending)
        {
            completion.TrySetException(exception);
        }
    }

    private static void KillAndDispose(IEngineProcess process)
    {
        try
        {
            process.Kill();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // El proceso ya puede haber muerto.
        }

        try
        {
            process.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nada más que liberar.
        }
    }

    private void RegisterCrashLocked()
    {
        var now = DateTime.UtcNow;
        while (_crashTimes.Count > 0 && now - _crashTimes.Peek() > CrashWindow)
        {
            _crashTimes.Dequeue();
        }

        _crashTimes.Enqueue(now);
        if (_crashTimes.Count >= MaxCrashes)
        {
            _permanentFailure = true;
            _permanentReason = $"ha fallado {MaxCrashes} veces en menos de 60 s";
        }
    }

    private bool IsPermanent
    {
        get
        {
            lock (_lock)
            {
                return _permanentFailure;
            }
        }
    }

    private bool IsDisposed
    {
        get
        {
            lock (_lock)
            {
                return _disposed;
            }
        }
    }

    private void ThrowIfPermanent()
    {
        lock (_lock)
        {
            ThrowIfPermanentLocked();
        }
    }

    private void ThrowIfPermanentLocked()
    {
        if (_permanentFailure)
        {
            throw new EngineUnavailableException(BuildMessage(_permanentReason!));
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(EngineClient));
        }
    }

    private void StopProcess(IEngineProcess process)
    {
        try
        {
            var id = Interlocked.Increment(ref _nextId);
            lock (_writeLock)
            {
                process.Input.WriteLine(WireCodec.EncodeRequest(new ShutdownRequest(id)));
                process.Input.Flush();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // El motor ya no lee: se fuerza la salida.
        }

        process.WaitForExit(ShutdownWaitMs);
        if (!process.HasExited)
        {
            try
            {
                process.Kill();
                process.WaitForExit(ShutdownWaitMs);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nada más que hacer: se cierra el descriptor.
            }
        }

        process.Dispose();
    }

    private static string BuildMessage(string reason)
        => $"El motor de reconocimiento no está disponible: {reason}. " +
           "Comprueba que 'argos-engine.exe' y la carpeta 'models' están junto a Argos.exe.";

    private static Exception Unexpected(string op)
        => new EngineRequestException($"El motor devolvió una respuesta inesperada para '{op}'.");

    private sealed record PendingRequest(string Op, TaskCompletionSource<EngineResponse> Completion);
}

/// <summary>
/// Proceso del motor y sus flujos. Abstracción interna que permite simular el motor
/// en las pruebas sin depender del ejecutable real.
/// </summary>
internal interface IEngineProcess : IDisposable
{
    int ProcessId { get; }

    TextWriter Input { get; }

    TextReader Output { get; }

    TextReader Error { get; }

    bool HasExited { get; }

    void Kill();

    bool WaitForExit(int milliseconds);
}

/// <summary>Proceso real lanzado con <see cref="Process"/>.</summary>
internal sealed class ProcessEngineProcess : IEngineProcess
{
    // El protocolo es UTF-8 sin BOM; Encoding.UTF8 escribe preámbulo y el motor lo rechaza.
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly Process _process;

    public ProcessEngineProcess(EngineOptions options)
    {
        var startInfo = new ProcessStartInfo(options.ExecutablePath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        startInfo.ArgumentList.Add("--models");
        startInfo.ArgumentList.Add(options.ModelsPath);
        if (options.ForceCpu)
        {
            startInfo.ArgumentList.Add("--cpu");
        }

        if (options.Fake)
        {
            startInfo.ArgumentList.Add("--fake");
        }

        _process = new Process { StartInfo = startInfo };
        _process.Start();
        try
        {
            _process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // La prioridad no es crítica; si el sistema no la permite, se sigue.
        }

        var input = _process.StandardInput;
        input.AutoFlush = true;
        Input = input;
        Output = _process.StandardOutput;
        Error = _process.StandardError;
    }

    public int ProcessId => _process.Id;

    public TextWriter Input { get; }

    public TextReader Output { get; }

    public TextReader Error { get; }

    public bool HasExited => _process.HasExited;

    public void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }
    }

    public bool WaitForExit(int milliseconds) => _process.WaitForExit(milliseconds);

    public void Dispose() => _process.Dispose();
}
