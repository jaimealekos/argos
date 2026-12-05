using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;

namespace Argos.Core.Geo;

/// <summary>
/// Caché en disco de las teselas del mapa. La tesela en disco se sirve sin red; los fallos no
/// se reintentan durante un minuto y, al pasarse del tope, se borran las más antiguas.
/// </summary>
public sealed class TileStore : IDisposable
{
    private const int MaxConcurrentDownloads = 16;
    private const int FailureCooldownSeconds = 60;
    private const int OfflineAfterFailures = 3;
    private const int PrefetchDelayMs = 25;
    private const int BasePrefetchMaxZoom = 5;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(5);
    private const string CacheExtension = ".tile";
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    private readonly TileSource _source;
    private readonly byte[][] _warningHashes;
    private readonly string _writeRoot;
    private readonly IReadOnlyList<string> _readRoots;
    private readonly long _maxCacheBytes;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _downloads = new(MaxConcurrentDownloads, MaxConcurrentDownloads);
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, DateTime> _failures = new(StringComparer.OrdinalIgnoreCase);
    private int _consecutiveFailures;
    private int _evictionRunning;
    private Task? _eviction;
    private long _cacheBytes;
    private long _retryAfterTicks;
    private int _activeRequests;
    private int _resourcesDisposed;
    private bool _disposed;

    /// <summary>
    /// Crea el almacén para un origen, una carpeta de caché y un tope de tamaño. Las teselas nuevas
    /// se escriben en <paramref name="cacheRoot"/>; <paramref name="readRoots"/> permite leer antes
    /// de otras cachés (por ejemplo, la de la colección abierta en solo lectura).
    /// </summary>
    public TileStore(TileSource source, string cacheRoot, long maxCacheBytes, HttpMessageHandler? handler = null,
        IReadOnlyList<string>? readRoots = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _warningHashes = source.WarningHashes.Select(static hash => Convert.FromHexString(hash)).ToArray();
        if (string.IsNullOrWhiteSpace(cacheRoot))
            throw new ArgumentException("Falta la carpeta de caché de teselas.", nameof(cacheRoot));
        _writeRoot = cacheRoot;
        _maxCacheBytes = maxCacheBytes;

        var roots = new List<string>();
        if (readRoots is not null)
        {
            foreach (string root in readRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    roots.Add(root);
            }
        }

        // La carpeta de escritura siempre se puede leer: si se descargó, la siguiente petición la
        // encuentra sin volver a la red.
        if (!roots.Any(root => string.Equals(root, _writeRoot, StringComparison.OrdinalIgnoreCase)))
            roots.Add(_writeRoot);
        _readRoots = roots;

        // Sin manejador inyectado se usa uno propio con más conexiones simultáneas y sin reutilizar
        // conexiones eternamente: las teselas de Esri tardan entre 65 y 175 ms y llegan en ráfagas.
        _http = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                MaxConnectionsPerServer = MaxConcurrentDownloads,
                PooledConnectionLifetime = PooledConnectionLifetime,
            }, disposeHandler: true)
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = RequestTimeout;
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Argos", Version()));

        // La caché portátil de la colección no tiene tope: recorrerla entera al abrir el mapa
        // (que se crea en el hilo de interfaz) no sirve para nada y puede tardar segundos.
        if (_maxCacheBytes != long.MaxValue)
        {
            _cacheBytes = MeasureCache();
            if (_cacheBytes > _maxCacheBytes)
                ScheduleEviction();
        }
    }

    /// <summary>Los últimos tres intentos de red fallaron.</summary>
    public bool IsOffline => Volatile.Read(ref _consecutiveFailures) >= OfflineAfterFailures;

    /// <summary>Espera que pidió la última respuesta 429 o 503 (Retry-After); null si no pidió ninguna.</summary>
    public TimeSpan? RetryAfter
    {
        get
        {
            long ticks = Volatile.Read(ref _retryAfterTicks);
            return ticks > 0 ? TimeSpan.FromTicks(ticks) : null;
        }
    }

    /// <summary>
    /// Zoom máximo con datos del origen; por encima se amplía la tesela de este zoom, salvo que el
    /// origen tenga <see cref="TileSource.Detail"/>.
    /// </summary>
    public int MaxZoom => _source.MaxZoom;

    /// <summary>Recoloreado que se aplica al decodificar las teselas de este origen.</summary>
    public TileRecolor Recolor => _source.Recolor;

    /// <summary>Tarea de limpieza en curso, para las pruebas.</summary>
    internal Task? EvictionTask => _eviction;

    /// <summary>Bytes que el almacén cree ocupados, para las pruebas.</summary>
    internal long CacheBytes => Volatile.Read(ref _cacheBytes);

    /// <summary>Devuelve la imagen (PNG o JPEG) de la tesela, del disco o de la red; null si no se puede.</summary>
    /// <exception cref="TileCacheWriteException">No se pudo guardar la tesela en la caché de escritura.</exception>
    public async Task<byte[]?> GetAsync(int z, int x, int y, bool hiDpi, CancellationToken ct)
    {
        if (!TryNormalize(z, x, y, out int nx, out int ny))
            return null;

        hiDpi = SupportsHiDpi(hiDpi);

        string path = CachePath(_writeRoot, z, nx, ny, hiDpi);
        if (TryGetCached(z, nx, ny, hiDpi, out byte[]? cached))
            return cached;
        if (RecentlyFailed(path))
            return null;

        // Tras liberar el almacén, las peticiones que aún tenía el mapa devuelven null en vez de
        // estrellarse contra el HttpClient o el semáforo ya liberados.
        Interlocked.Increment(ref _activeRequests);
        try
        {
            if (Volatile.Read(ref _disposed))
                return null;

            await _downloads.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (TryGetCached(z, nx, ny, hiDpi, out cached))
                    return cached;
                if (RecentlyFailed(path))
                    return null;

                string url = BuildUrl(z, nx, ny, hiDpi);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url)
                    {
                        Version = HttpVersion.Version20,
                        VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
                    };
                    // ResponseContentRead: así HttpClient.Timeout cubre también la lectura del cuerpo.
                    using HttpResponseMessage response = await _http
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                        .ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        SetRetryAfter(response);
                        MarkFailure(path, countsForOffline: (int)response.StatusCode >= 500);
                        return null;
                    }

                    Volatile.Write(ref _retryAfterTicks, 0);
                    byte[] png = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    if (!IsImage(png) || IsWarningTile(png))
                    {
                        MarkFailure(path, countsForOffline: false);
                        return null;
                    }

                    Volatile.Write(ref _consecutiveFailures, 0);
                    WriteTile(path, png);
                    return png;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
                    || (ex is IOException and not TileCacheWriteException))
                {
                    Volatile.Write(ref _retryAfterTicks, 0);
                    MarkFailure(path, countsForOffline: true);
                    return null;
                }
            }
            finally
            {
                _downloads.Release();
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeRequests) == 0 && Volatile.Read(ref _disposed))
                DisposeResources();
        }
    }

    /// <summary>
    /// Guarda la tesela descargada. Si otro hilo la está leyendo, en Windows no se puede
    /// reemplazar: se da por guardada (ya está en disco) y se descarta el temporal.
    /// </summary>
    private void WriteTile(string path, byte[] png)
    {
        lock (_writeLock)
        {
            long previous = File.Exists(path) ? new FileInfo(path).Length : 0;
            // Temporal único por escritura: dos almacenes distintos (mapa y precarga) pueden
            // pedir la misma tesela a la vez y no deben compartir ni pisar el temporal.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool written = false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temp, png);
                try
                {
                    File.Move(temp, path, overwrite: true);
                    written = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Un lector tiene abierta la tesela y Windows no deja reemplazarla; como ya
                    // está en disco, la descarga es válida. Cualquier otro fallo sí es un error.
                    if (!File.Exists(path))
                        throw;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DeleteTemp(temp);
                throw new TileCacheWriteException(path, png, ex);
            }

            DeleteTemp(temp);
            Touch(path, _writeRoot);
            if (!written)
                return;

            Interlocked.Add(ref _cacheBytes, png.Length - previous);
            if (Volatile.Read(ref _cacheBytes) > _maxCacheBytes)
                ScheduleEviction();
        }
    }

    /// <summary>
    /// Indica si la tesela ya está en alguna caché de lectura sin abrir ni leer el fichero. La
    /// precarga lo usa para saltarse lo descargado sin recorrer la caché entera en cada pasada.
    /// </summary>
    public bool HasCached(int z, int x, int y, bool hiDpi)
    {
        if (!TryNormalize(z, x, y, out int nx, out int ny))
            return false;

        bool retina = SupportsHiDpi(hiDpi);
        foreach (string root in _readRoots)
        {
            if (File.Exists(CachePath(root, z, nx, ny, retina)))
                return true;
        }

        return false;
    }

    /// <summary>Lee una tesela solo del disco, sin esperas ni red; mira primero las cachés de lectura.</summary>
    public bool TryGetCached(int z, int x, int y, bool hiDpi, out byte[]? png)
    {
        if (!TryNormalize(z, x, y, out int nx, out int ny))
        {
            png = null;
            return false;
        }

        bool retina = SupportsHiDpi(hiDpi);
        foreach (string root in _readRoots)
        {
            string path = CachePath(root, z, nx, ny, retina);
            if (!File.Exists(path))
                continue;

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (IsWarningTile(bytes))
                    continue;

                // Solo la caché propia mantiene su fecha de acceso: la de la colección puede estar
                // en una unidad de red o en solo lectura y no se toca.
                Touch(path, root);
                png = bytes;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Una raíz ilegible no impide probar la siguiente.
            }
        }

        png = null;
        return false;
    }

    /// <summary>
    /// Descarga una sola vez los zooms 0–5 para tener el mundo entero sin conexión. Si ya están,
    /// no vuelve a pedirlos.
    /// </summary>
    public async Task PrefetchBaseAsync(bool hiDpi, CancellationToken ct)
    {
        hiDpi = SupportsHiDpi(hiDpi);
        string marker = Path.Combine(_writeRoot, _source.Name, hiDpi ? ".prefetched-2x" : ".prefetched");
        if (File.Exists(marker))
            return;

        bool allOk = true;
        for (int z = 0; z <= BasePrefetchMaxZoom; z++)
        {
            int side = 1 << z;
            for (int x = 0; x < side; x++)
            {
                for (int y = 0; y < side; y++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryGetCached(z, x, y, hiDpi, out _))
                        continue;

                    byte[]? png = await GetAsync(z, x, y, hiDpi, ct).ConfigureAwait(false);
                    if (png is null)
                    {
                        allOk = false;
                        if (IsOffline)
                            return;
                        continue;
                    }

                    await Task.Delay(PrefetchDelayMs, ct).ConfigureAwait(false);
                }
            }
        }

        if (allOk)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed))
            return;
        Volatile.Write(ref _disposed, true);

        // Las peticiones que ya estaban en vuelo terminan y liberan los recursos al salir; las que
        // lleguen después de este punto devuelven null (un mapa viejo puede seguir pintando).
        if (Volatile.Read(ref _activeRequests) == 0)
            DisposeResources();
    }

    private void DisposeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
            return;
        _http.Dispose();
        _downloads.Dispose();
    }

    private static void DeleteTemp(string temp)
    {
        try
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si el temporal no se puede borrar, el siguiente intento lo sobrescribe.
        }
    }

    private void SetRetryAfter(HttpResponseMessage response)
    {
        long ticks = 0;
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
            && response.Headers.RetryAfter is { } retry)
        {
            TimeSpan wait = retry.Delta ?? (retry.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.Zero);
            if (wait > TimeSpan.Zero)
                ticks = wait.Ticks;
        }

        Volatile.Write(ref _retryAfterTicks, ticks);
    }

    private bool TryNormalize(int z, int x, int y, out int normalizedX, out int normalizedY)
    {
        if (z < 0 || z > _source.MaxZoom)
        {
            normalizedX = 0;
            normalizedY = 0;
            return false;
        }

        long side = 1L << z;
        normalizedX = (int)(((x % side) + side) % side);
        normalizedY = y;
        return y >= 0 && y < side;
    }

    private string CachePath(string root, int z, int x, int y, bool hiDpi)
    {
        string suffix = hiDpi ? "@2x" : string.Empty;
        return Path.Combine(root, _source.Name,
            z.ToString(CultureInfo.InvariantCulture),
            x.ToString(CultureInfo.InvariantCulture),
            y.ToString(CultureInfo.InvariantCulture) + suffix + CacheExtension);
    }

    private void Touch(string path, string root)
    {
        if (!string.Equals(root, _writeRoot, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // La fecha de acceso solo alimenta el desalojo; no poder escribirla no invalida la lectura.
        }
    }

    private string BuildUrl(int z, int x, int y, bool hiDpi)
    {
        string subdomain = _source.Subdomains.Count == 0
            ? string.Empty
            : _source.Subdomains[Math.Abs(x + y) % _source.Subdomains.Count];

        return _source.UrlTemplate
            .Replace("{s}", subdomain)
            .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
            .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
            .Replace("{y}", y.ToString(CultureInfo.InvariantCulture))
            .Replace("{r}", hiDpi ? "@2x" : string.Empty);
    }

    private bool RecentlyFailed(string path) =>
        _failures.TryGetValue(path, out DateTime failed) &&
        DateTime.UtcNow - failed < TimeSpan.FromSeconds(FailureCooldownSeconds);

    private void MarkFailure(string path, bool countsForOffline)
    {
        _failures[path] = DateTime.UtcNow;
        if (countsForOffline)
            Interlocked.Increment(ref _consecutiveFailures);
    }

    private bool SupportsHiDpi(bool hiDpi) => hiDpi && _source.UrlTemplate.Contains("{r}", StringComparison.Ordinal);

    // Un portal cautivo o una página de error llegan con 200 y HTML: solo se aceptan imágenes.
    private static bool IsImage(byte[] bytes) => StartsWith(bytes, PngSignature) || StartsWith(bytes, JpegSignature);

    // World Street Map responde 200 image/jpeg con una tesela de aviso donde no tiene datos. Si su
    // huella está configurada, se trata como fallo para que entre el respaldo Canvas (tarea 73).
    private bool IsWarningTile(byte[] bytes)
    {
        if (_warningHashes.Length == 0)
            return false;

        byte[] hash = SHA256.HashData(bytes);
        foreach (byte[] warning in _warningHashes)
        {
            if (CryptographicOperations.FixedTimeEquals(hash, warning))
                return true;
        }

        return false;
    }

    private static bool StartsWith(byte[] bytes, byte[] signature) =>
        bytes.Length >= signature.Length && bytes.AsSpan(0, signature.Length).SequenceEqual(signature);

    private void ScheduleEviction()
    {
        if (Volatile.Read(ref _cacheBytes) <= _maxCacheBytes)
            return;
        if (Interlocked.CompareExchange(ref _evictionRunning, 1, 0) != 0)
            return;

        _eviction = Task.Run(() =>
        {
            try
            {
                Evict();
            }
            finally
            {
                Volatile.Write(ref _evictionRunning, 0);
            }
        });
    }

    private long MeasureCache()
    {
        string directory = Path.Combine(_writeRoot, _source.Name);
        if (!Directory.Exists(directory))
            return 0;

        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*" + CacheExtension, SearchOption.AllDirectories))
                total += new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Una caché ilegible se trata como vacía; se corregirá al escribir.
        }
        return total;
    }

    private void Evict()
    {
        try
        {
            string directory = Path.Combine(_writeRoot, _source.Name);
            if (!Directory.Exists(directory))
            {
                Volatile.Write(ref _cacheBytes, 0);
                return;
            }

            var files = new List<FileInfo>();
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*" + CacheExtension, SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                total += info.Length;
                files.Add(info);
            }

            if (total <= _maxCacheBytes)
            {
                Volatile.Write(ref _cacheBytes, total);
                return;
            }

            files.Sort(static (a, b) => a.LastAccessTimeUtc.CompareTo(b.LastAccessTimeUtc));
            foreach (FileInfo file in files)
            {
                if (total <= _maxCacheBytes)
                    break;
                try
                {
                    total -= file.Length;
                    file.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Un fichero en uso se queda; se intentará en la siguiente limpieza.
                }
            }

            Volatile.Write(ref _cacheBytes, total);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // La limpieza no debe romper la descarga de teselas.
        }
    }

    private static string Version()
    {
        System.Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null ? "0.0" : version.ToString(2);
    }
}

/// <summary>
/// Fallo al guardar una tesela en la caché (disco lleno, sin permiso, ruta no disponible). La
/// imagen descargada viaja en <see cref="Content"/> para que el mapa pueda seguir pintándola.
/// </summary>
public sealed class TileCacheWriteException : IOException
{
    /// <summary>Crea el error con la ruta que no se pudo escribir y la tesela descargada.</summary>
    public TileCacheWriteException(string path, byte[] content, Exception inner)
        : base($"No puedo guardar la tesela en '{path}'. Comprueba el espacio y los permisos de la caché.", inner)
    {
        Content = content;
    }

    /// <summary>Imagen descargada que no se pudo cachear.</summary>
    public byte[] Content { get; }
}
