using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Argos.Core.Settings;

namespace Argos.Core.Audio;

/// <summary>Estado de la descarga del modelo grande de Whisper.</summary>
public enum WhisperModelState { NotInstalled, Downloading, Verifying, Installed, Failed }

/// <summary>Foto instantánea del almacén del modelo, para la interfaz.</summary>
public sealed record WhisperModelStatus(WhisperModelState State, string? InstalledPath,
    long BytesDone, long BytesTotal, double BytesPerSecond, TimeSpan? Remaining,
    bool? UpdateAvailable, string? Error);

/// <summary>
/// Localiza, descarga y verifica el modelo grande de Whisper. La descarga se reanuda y se
/// reconecta si la conexión se atasca; una instancia por aplicación.
/// </summary>
public sealed class WhisperModelStore : IDisposable
{
    private const long ReserveBytes = 100L * 1024 * 1024;
    private const int BufferSize = 81920;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromMilliseconds(250);

    private readonly TranscriberSettings _settings;
    private readonly string _installDirectory;
    private readonly string _appDirectory;
    private readonly HttpClient _http;
    private readonly HttpClient _headHttp;
    private readonly object _statusLock = new();
    private readonly object _downloadLock = new();

    private WhisperModelStatus _status;
    private Task? _download;
    private CancellationTokenSource? _downloadCts;
    private string? _serverSha256;
    private long? _serverSize;
    private DateTime _lastProgressUtc;
    private bool _disposed;

    /// <summary>
    /// Crea el almacén. El modelo se busca primero en <paramref name="settings"/> y luego en
    /// <paramref name="installDirectory"/> y <c>models\whisper</c> junto a Argos.exe.
    /// </summary>
    public WhisperModelStore(TranscriberSettings settings, string installDirectory, string appDirectory,
        HttpMessageHandler? handler = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (string.IsNullOrWhiteSpace(installDirectory))
            throw new ArgumentException("Falta la carpeta de instalación del modelo.", nameof(installDirectory));
        if (string.IsNullOrWhiteSpace(appDirectory))
            throw new ArgumentException("Falta la carpeta de la aplicación.", nameof(appDirectory));

        _installDirectory = installDirectory;
        _appDirectory = appDirectory;
        _http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        // Hugging Face pone X-Linked-ETag y X-Linked-Size en el 302 inicial; el CDN final no los
        // trae. El HEAD no sigue redirecciones para poder leer las cabeceras del 302.
        _headHttp = new HttpClient(
            handler ?? new SocketsHttpHandler { AllowAutoRedirect = false },
            disposeHandler: handler is null)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        string? model = FindModel();
        long partSize = PartSize();
        _status = model is null
            ? new WhisperModelStatus(WhisperModelState.NotInstalled, null, partSize, settings.ModelSize,
                0, null, null, null)
            : new WhisperModelStatus(WhisperModelState.Installed, model, LengthOf(model), LengthOf(model),
                0, null, null, null);
    }

    /// <summary>Estado actual; nunca es null y se puede leer desde cualquier hilo.</summary>
    public WhisperModelStatus Status
    {
        get
        {
            lock (_statusLock)
                return _status;
        }
    }

    /// <summary>Cambios de estado; durante una descarga se dispara como mucho cuatro veces por segundo.</summary>
    public event EventHandler<WhisperModelStatus>? StatusChanged;

    /// <summary>Tiempo máximo para obtener las cabeceras de una petición; 30 s por defecto.</summary>
    public TimeSpan HeaderTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Comprobación de espacio libre para las pruebas; recibe los bytes necesarios y la unidad.</summary>
    internal Func<long, string, bool>? FreeSpaceProbe { get; set; }

    /// <summary>Ruta del modelo encontrado en el orden del contrato, o null si no hay ninguno.</summary>
    public string? ModelPath => FindModel();

    /// <summary>Descarga el modelo o actualiza el instalado. La segunda llamada concurrente devuelve la misma tarea.</summary>
    public Task DownloadAsync(CancellationToken ct = default)
    {
        lock (_downloadLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WhisperModelStore));
            if (_download is { IsCompleted: false })
                return _download;

            // La E/S se ejecuta fuera del hilo que llama y del bloqueo; el CTS queda visible
            // para que Cancel() funcione aunque la tarea aún no haya empezado.
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _downloadCts = cts;
            _download = Task.Run(() => RunDownloadAsync(cts));
            return _download;
        }
    }

    /// <summary>Detiene la descarga; lo descargado queda en el <c>.part</c> para reanudarlo.</summary>
    public void Cancel()
    {
        lock (_downloadLock)
            _downloadCts?.Cancel();
    }

    /// <summary>Pregunta al servidor si hay una versión nueva. Sin red devuelve false y deja el error en el estado.</summary>
    public async Task<bool> CheckForUpdateAsync(CancellationToken ct = default)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(WhisperModelStore));

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HeaderTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Head, _settings.ModelUrl);
            using HttpResponseMessage response = await _headHttp
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);

            // El 302 de Hugging Face es correcto: lleva las cabeceras de la versión.
            if ((int)response.StatusCode >= 400)
            {
                SetUpdateError(
                    $"El servidor respondió {(int)response.StatusCode} al buscar la versión del modelo. Puedes reintentarlo.");
                return false;
            }

            string? hash = ReadHeader(response, "X-Linked-ETag");
            long? size = ParseSize(ReadHeader(response, "X-Linked-Size"))
                ?? response.Content?.Headers.ContentLength;
            _serverSha256 = hash;
            _serverSize = size;

            if (hash is null)
            {
                SetUpdateError(
                    "El servidor no indica la huella del modelo; no se puede saber si hay versión nueva");
                return false;
            }

            string expected = ReadInstalledHash() ?? _settings.ModelSha256;
            bool available = !string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase);
            UpdateStatus(status => status with { UpdateAvailable = available, Error = null });
            return available;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            SetUpdateError("La comprobación de versión del modelo tardó demasiado. Puedes reintentarlo.");
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            SetUpdateError(
                $"No se pudo comprobar si hay versión nueva del modelo: {ex.Message}. Puedes reintentarlo.");
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        lock (_downloadLock)
            _downloadCts?.Cancel();
        _http.Dispose();
        _headHttp.Dispose();
    }

    private async Task RunDownloadAsync(CancellationTokenSource cts)
    {
        try
        {
            await DownloadCoreAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            PublishCancelled();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetFailed($"No se pudo descargar el modelo de voz: {ex.Message}. Puedes reintentarlo.");
            throw;
        }
        finally
        {
            lock (_downloadLock)
            {
                if (ReferenceEquals(_downloadCts, cts))
                    _downloadCts = null;
            }

            cts.Dispose();
        }
    }

    private async Task DownloadCoreAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_installDirectory);

        long expectedSize = _settings.ModelSize;
        string expectedHash = _settings.ModelSha256;
        if (File.Exists(InstalledPath))
        {
            // Una actualización se verifica con la huella y el tamaño que anuncia el servidor.
            if (_serverSha256 is null || _serverSize is null)
            {
                HeadInfo? head = await RequestHeadAsync(ct).ConfigureAwait(false);
                if (head is null)
                {
                    SetFailed(
                        $"No se pudo comprobar la versión nueva del modelo en {_settings.ModelUrl}. Puedes reintentarlo.");
                    return;
                }

                _serverSha256 = head.Hash;
                _serverSize = head.Size;
            }

            if (string.IsNullOrWhiteSpace(_serverSha256))
            {
                SetFailed(
                    "El servidor no indica la huella del modelo; no se puede verificar la actualización.");
                return;
            }

            expectedHash = _serverSha256;
            if (_serverSize is > 0)
                expectedSize = _serverSize.Value;
        }

        long partBefore = PartSize();
        long missing = Math.Max(0, expectedSize - partBefore);
        if (!HasFreeSpace(missing + ReserveBytes, out string drive))
        {
            double neededGb = (missing + ReserveBytes) / (1024.0 * 1024 * 1024);
            SetFailed($"Hacen falta {neededGb.ToString("0.#", CultureInfo.InvariantCulture)} GB libres en {drive}");
            return;
        }

        int reconnectStreak = 0;
        bool rangeRestarted = false;
        Exception? lastError = null;
        SetStatus(new WhisperModelStatus(WhisperModelState.Downloading, null, partBefore, expectedSize,
            0, null, null, null), force: true);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long before = PartSize();
            bool stalled = false;
            try
            {
                stalled = await DownloadAttemptAsync(expectedSize, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (DownloadHttpException ex) when (IsNonTransient(ex.ResponseCode))
            {
                if (ex.ResponseCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
                    !rangeRestarted && PartSize() > 0)
                {
                    // Un .part más grande que el modelo: se reinicia una vez desde cero.
                    TryDelete(PartPath);
                    rangeRestarted = true;
                    reconnectStreak = 0;
                    continue;
                }

                SetFailed(
                    $"El servidor respondió {(int)ex.ResponseCode} {ex.ResponseCode} al descargar el modelo. " +
                    "Puedes reintentarlo.");
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                lastError = ex;
            }

            long after = PartSize();
            if (after > before)
                reconnectStreak = 0;
            else
                reconnectStreak++;

            if (after >= expectedSize)
                break;

            if (reconnectStreak >= _settings.MaxAttempts)
            {
                SetFailed(
                    $"No se pudo descargar el modelo tras {_settings.MaxAttempts} intentos. " +
                    $"Último error: {lastError?.Message ?? "la conexión no avanzó"}. Puedes reintentarlo.");
                return;
            }

            if (stalled || after == before)
                await Task.Delay(ReconnectDelay, ct).ConfigureAwait(false);
        }

        SetStatus(new WhisperModelStatus(WhisperModelState.Verifying, null, expectedSize, expectedSize,
            0, null, null, null), force: true);

        string hash = await ComputeSha256Async(PartPath, ct).ConfigureAwait(false);
        long length = LengthOf(PartPath);
        bool valid = length == expectedSize &&
            string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase);
        if (!valid)
        {
            TryDelete(PartPath);
            SetFailed("La descarga llegó dañada; vuelve a intentarlo");
            return;
        }

        File.Move(PartPath, InstalledPath, overwrite: true);

        string? error = null;
        try
        {
            WriteHashAtomically(hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // El modelo ya está instalado y sirve; solo falta la huella para las actualizaciones.
            error = $"El modelo se instaló, pero no se pudo guardar su huella: {ex.Message}";
        }

        _serverSha256 = null;
        _serverSize = null;
        SetStatus(new WhisperModelStatus(WhisperModelState.Installed, InstalledPath, length, length,
            0, null, false, error), force: true);
    }

    private void WriteHashAtomically(string hash)
    {
        string temp = HashPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, hash);
            File.Move(temp, HashPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private async Task<bool> DownloadAttemptAsync(long expectedSize, CancellationToken ct)
    {
        long offset = PartSize();
        using var request = new HttpRequestMessage(HttpMethod.Get, _settings.ModelUrl);
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);

        HttpResponseMessage response;
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(HeaderTimeout);
            try
            {
                response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // El servidor no dio cabeceras a tiempo: se trata como un atasco y se reintenta.
                return true;
            }
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new DownloadHttpException(response.StatusCode,
                    $"El servidor respondió {(int)response.StatusCode} {response.ReasonPhrase}.");

            // Un servidor que ignora Range devuelve 200: se empieza de cero.
            bool restart = offset > 0 && response.StatusCode == HttpStatusCode.OK;
            long bytesDone = restart ? 0 : offset;

            await using Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var file = new FileStream(PartPath, restart ? FileMode.Create : FileMode.Append,
                FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

            byte[] buffer = new byte[BufferSize];
            var window = Stopwatch.StartNew();
            long windowBytes = 0;
            DateTime startedUtc = DateTime.UtcNow;
            long startBytes = bytesDone;

            while (true)
            {
                int read;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    readCts.CancelAfter(_settings.StallWindow);
                    try
                    {
                        read = await source.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // La conexión no dio nada en la ventana de atasco: se reanuda con otra.
                        return true;
                    }
                }

                if (read == 0)
                    break;

                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                bytesDone += read;
                windowBytes += read;

                if (window.Elapsed >= _settings.StallWindow)
                {
                    double speed = windowBytes / window.Elapsed.TotalSeconds;
                    if (speed < _settings.StallMinBytesPerSecond)
                        return true;

                    window.Restart();
                    windowBytes = 0;
                }

                ReportDownloadProgress(bytesDone, expectedSize, startBytes, startedUtc);
            }

            await file.FlushAsync(ct).ConfigureAwait(false);
            return false;
        }
    }

    private async Task<HeadInfo?> RequestHeadAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HeaderTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, _settings.ModelUrl);
            using HttpResponseMessage response = await _headHttp
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode >= 400)
                return null;

            return new HeadInfo(ReadHeader(response, "X-Linked-ETag"),
                ParseSize(ReadHeader(response, "X-Linked-Size"))
                    ?? response.Content?.Headers.ContentLength);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private void ReportDownloadProgress(long bytesDone, long expectedSize, long startBytes, DateTime startedUtc)
    {
        double seconds = Math.Max(0.001, (DateTime.UtcNow - startedUtc).TotalSeconds);
        double speed = Math.Max(0, (bytesDone - startBytes) / seconds);
        TimeSpan? remaining = speed > 0 && expectedSize > bytesDone
            ? TimeSpan.FromSeconds((expectedSize - bytesDone) / speed)
            : null;

        SetStatus(new WhisperModelStatus(WhisperModelState.Downloading, null, bytesDone, expectedSize,
            speed, remaining, null, null));
    }

    private void PublishCancelled()
    {
        string? model = FindModel();
        long partSize = PartSize();
        WhisperModelStatus status = model is null
            ? new WhisperModelStatus(WhisperModelState.NotInstalled, null, partSize, _settings.ModelSize,
                0, null, null, null)
            : new WhisperModelStatus(WhisperModelState.Installed, model, LengthOf(model), LengthOf(model),
                0, null, null, null);
        SetStatus(status, force: true);
    }

    private void SetFailed(string message)
    {
        SetStatus(new WhisperModelStatus(WhisperModelState.Failed, null, PartSize(), _settings.ModelSize,
            0, null, null, message), force: true);
    }

    private void SetUpdateError(string message) =>
        UpdateStatus(status => status with { UpdateAvailable = null, Error = message });

    private void UpdateStatus(Func<WhisperModelStatus, WhisperModelStatus> change)
    {
        WhisperModelStatus status;
        lock (_statusLock)
        {
            _status = change(_status);
            status = _status;
        }

        StatusChanged?.Invoke(this, status);
    }

    private void SetStatus(WhisperModelStatus status, bool force = false)
    {
        DateTime now = DateTime.UtcNow;
        bool raise;
        lock (_statusLock)
        {
            bool throttled = !force &&
                status.State == WhisperModelState.Downloading &&
                _status.State == WhisperModelState.Downloading &&
                now - _lastProgressUtc < ProgressInterval;
            _status = status;
            raise = !throttled;
            if (raise)
                _lastProgressUtc = now;
        }

        if (raise)
            StatusChanged?.Invoke(this, status);
    }

    private string? FindModel()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ModelPath) && File.Exists(_settings.ModelPath))
            return _settings.ModelPath;

        if (File.Exists(InstalledPath))
            return InstalledPath;

        string bundled = Path.Combine(_appDirectory, "models", "whisper", TranscriberSettings.ModelFileName);
        return File.Exists(bundled) ? bundled : null;
    }

    private string? ReadInstalledHash()
    {
        try
        {
            if (!File.Exists(HashPath))
                return null;
            string text = File.ReadAllText(HashPath).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool HasFreeSpace(long required, out string drive)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(_installDirectory)) ?? _installDirectory;
        drive = root.TrimEnd('\\');
        if (FreeSpaceProbe is not null)
            return FreeSpaceProbe(required, drive);

        try
        {
            var info = new DriveInfo(root);
            return !info.IsReady || info.AvailableFreeSpace >= required;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Una ruta de red o una unidad no medible no bloquea la descarga.
            return true;
        }
    }

    private long PartSize()
    {
        try
        {
            var info = new FileInfo(PartPath);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long LengthOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si no se puede borrar ahora, la siguiente descarga lo sobrescribe.
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string? ReadHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out IEnumerable<string>? values))
            return values.FirstOrDefault()?.Trim().Trim('"');
        if (response.Content?.Headers.TryGetValues(name, out values) == true)
            return values.FirstOrDefault()?.Trim().Trim('"');
        return null;
    }

    private static long? ParseSize(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long size) ? size : null;

    private static bool IsNonTransient(HttpStatusCode status) =>
        (int)status is >= 400 and < 500 &&
        status is not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests;

    private string InstalledPath => Path.Combine(_installDirectory, TranscriberSettings.ModelFileName);

    private string PartPath => InstalledPath + ".part";

    private string HashPath => InstalledPath + ".sha256";

    private sealed record HeadInfo(string? Hash, long? Size);

    private sealed class DownloadHttpException(HttpStatusCode statusCode, string message)
        : HttpRequestException(message)
    {
        public HttpStatusCode ResponseCode { get; } = statusCode;
    }
}
