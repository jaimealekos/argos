using System.Diagnostics;

namespace Argos.Core.Geo;

/// <summary>Banda de la precarga: hasta <paramref name="MaxZoom"/> se usa el mismo radio en metros.</summary>
public sealed record TilePrefetchBand(int MaxZoom, double RadiusMeters);

/// <summary>
/// Parámetros de la precarga de teselas del mapa. Los valores por defecto están en
/// <c>AppSettings.MapPrefetchBands</c>; el radio encoge al acercar para que el número de teselas
/// no se multiplique por cuatro en cada nivel.
/// </summary>
public sealed record TilePrefetchOptions(
    IReadOnlyList<TilePrefetchBand> Bands,
    int MaxZoom = 19,
    int MaxRequestsPerSecond = 4)
{
    /// <summary>Banda por defecto: 50 km hasta el zoom 8, 10 km hasta el 12, 2 km hasta el 15 y 400 m después.</summary>
    public static TilePrefetchOptions Default { get; } = new(
    [
        new(8, 50_000),
        new(12, 10_000),
        new(15, 2_000),
        new(18, 400),
        new(19, 400),
    ]);

    /// <summary>Radio que corresponde a un zoom; por encima de la última banda se mantiene el suyo.</summary>
    public double RadiusFor(int zoom)
    {
        if (Bands.Count == 0)
            throw new InvalidOperationException("La precarga del mapa necesita al menos una banda de radio.");

        foreach (TilePrefetchBand band in Bands)
        {
            if (zoom <= band.MaxZoom)
                return band.RadiusMeters;
        }

        return Bands[^1].RadiusMeters;
    }
}

/// <summary>Un almacén de teselas y el rango de zooms que se precarga de él.</summary>
public sealed record TilePrefetchTarget(TileStore Store, int MinZoom, int MaxZoom);

/// <summary>Avance de la precarga: teselas procesadas (descargadas o ya en disco) y total.</summary>
public sealed record TilePrefetchProgress(int Done, int Total);

/// <summary>Resultado de una pasada de precarga. <paramref name="Error"/> no es null si se detuvo al no poder guardar una tesela.</summary>
public sealed record TilePrefetchResult(int Total, int Downloaded, int Skipped, int Failed, string? Error = null);

/// <summary>
/// Precarga en segundo plano las teselas de un radio alrededor de las fotos con GPS, para todos
/// los zooms del mapa. Salta las que ya están, va de una en una y a ritmo bajo, y se detiene si la
/// red falla: lo descargado queda y la siguiente pasada continúa donde se quedó.
/// </summary>
public sealed class TilePrefetcher
{
    private const int ProgressEvery = 100;
    private const double EarthCircumferenceMeters = 40_075_016.686;

    /// <summary>A partir de estos fallos seguidos la espera crece en cada intento.</summary>
    internal const int BackoffAfterFailures = 3;

    /// <summary>Si la racha de fallos llega aquí, la pasada se detiene y se reanuda en la siguiente.</summary>
    internal const int MaxConsecutiveFailures = 6;

    private static readonly TimeSpan MaxFailureDelay = TimeSpan.FromMinutes(5);

    private readonly IReadOnlyList<TilePrefetchTarget> _targets;
    private readonly TilePrefetchOptions _options;

    /// <summary>Crea la precarga para uno o varios almacenes. No descarga nada hasta <see cref="RunAsync"/>.</summary>
    public TilePrefetcher(IReadOnlyList<TilePrefetchTarget> targets, TilePrefetchOptions options)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
            throw new ArgumentException("La precarga del mapa necesita al menos un almacén.", nameof(targets));

        foreach (TilePrefetchTarget target in targets)
        {
            ArgumentNullException.ThrowIfNull(target.Store, nameof(targets));
            if (target.MinZoom < 0 || target.MaxZoom < target.MinZoom)
                throw new ArgumentException("El rango de zooms de la precarga no es válido.", nameof(targets));
        }

        _targets = targets;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Espera entre peticiones de red; inyectable para no esperar en las pruebas.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>
    /// Calcula las teselas únicas de un radio alrededor de cada punto, en cada zoom del rango.
    /// Las coordenadas repetidas o muy cercanas no repiten tesela.
    /// </summary>
    public static IReadOnlyList<(int Zoom, int X, int Y)> ComputeTiles(
        IReadOnlyList<GeoPoint> points, TilePrefetchOptions options, int minZoom, int maxZoom)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(options);

        var tiles = new HashSet<(int Zoom, int X, int Y)>();
        int firstZoom = Math.Max(0, minZoom);
        int lastZoom = Math.Min(options.MaxZoom, maxZoom);
        for (int zoom = firstZoom; zoom <= lastZoom; zoom++)
        {
            double radius = options.RadiusFor(zoom);
            if (radius <= 0)
                continue;

            long side = 1L << zoom;
            foreach (GeoPoint point in points)
            {
                if (!IsValid(point))
                    continue;

                // Web Mercator no cubre los polos: sin recortar la latitud, el radio en metros
                // crece sin límite al acercarse a 90° y el barrido saldría del mundo.
                double latitude = Math.Clamp(point.Lat, -WebMercator.MaxLat, WebMercator.MaxLat);
                (double worldX, double worldY) = WebMercator.ToWorld(latitude, point.Lon);
                double metersPerWorldUnit =
                    EarthCircumferenceMeters * Math.Max(Math.Cos(latitude * Math.PI / 180), 1e-9);
                double delta = radius / metersPerWorldUnit;

                (long minX, long maxX) = XRange(worldX, delta, side);
                // Aunque el radio cubra el mundo entero, los topes de Y lo dejan en 0..side-1.
                long minY = Math.Max(0, (long)Math.Floor((worldY - delta) * side));
                long maxY = Math.Min(side - 1, (long)Math.Floor((worldY + delta) * side));

                for (long x = minX; x <= maxX; x++)
                {
                    int normalizedX = (int)(((x % side) + side) % side);
                    for (long y = minY; y <= maxY; y++)
                        tiles.Add((zoom, normalizedX, (int)y));
                }
            }
        }

        return tiles
            .OrderBy(tile => tile.Zoom)
            .ThenBy(tile => tile.X)
            .ThenBy(tile => tile.Y)
            .ToArray();
    }

    /// <summary>
    /// Columnas X que cubre el radio en un mundo de <paramref name="side"/> columnas. Con un delta
    /// justo por debajo de media vuelta el barrido puede tocar <c>side + 1</c> enteros; se acota a
    /// <c>side</c> para no repetir la columna que da la vuelta.
    /// </summary>
    internal static (long Min, long Max) XRange(double worldX, double delta, long side)
    {
        if (delta * 2 * side >= side)
            return (0, side - 1);

        long min = (long)Math.Floor((worldX - delta) * side);
        long max = Math.Min((long)Math.Floor((worldX + delta) * side), min + side - 1);
        return (min, max);
    }

    /// <summary>
    /// Descarga las teselas que falten, de una en una y con el ritmo configurado. Devuelve el
    /// recuento; si <paramref name="ct"/> se cancela, lanza <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<TilePrefetchResult> RunAsync(IReadOnlyList<GeoPoint> points,
        IProgress<TilePrefetchProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(points);

        var plans = new List<(TilePrefetchTarget Target, IReadOnlyList<(int Zoom, int X, int Y)> Tiles)>();
        int total = 0;
        foreach (TilePrefetchTarget target in _targets)
        {
            IReadOnlyList<(int Zoom, int X, int Y)> tiles =
                ComputeTiles(points, _options, target.MinZoom, target.MaxZoom);
            plans.Add((target, tiles));
            total += tiles.Count;
        }

        int done = 0;
        int downloaded = 0;
        int skipped = 0;
        int failed = 0;
        int consecutiveFailures = 0;
        TimeSpan interval = _options.MaxRequestsPerSecond <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(1.0 / _options.MaxRequestsPerSecond);

        progress?.Report(new TilePrefetchProgress(0, total));
        foreach ((TilePrefetchTarget target, IReadOnlyList<(int Zoom, int X, int Y)> tiles) in plans)
        {
            foreach ((int zoom, int x, int y) in tiles)
            {
                ct.ThrowIfCancellationRequested();

                // Basta con que el fichero exista: leerlo y calcular su huella por cada tesela ya
                // descargada convertiría la segunda pasada en una lectura completa de la caché.
                if (target.Store.HasCached(zoom, x, y, hiDpi: false))
                {
                    done++;
                    skipped++;
                    Report(progress, done, total);
                    continue;
                }

                byte[]? tile;
                try
                {
                    tile = await target.Store.GetAsync(zoom, x, y, hiDpi: false, ct).ConfigureAwait(false);
                }
                catch (TileCacheWriteException ex)
                {
                    done++;
                    failed++;
                    Report(progress, done, total);
                    Trace.TraceError($"No puedo guardar la tesela {zoom}/{x}/{y} de la precarga del mapa: {ex.Message}");
                    return new TilePrefetchResult(total, downloaded, skipped, failed, ex.Message);
                }

                done++;
                if (tile is null)
                {
                    failed++;
                    consecutiveFailures++;
                    Report(progress, done, total);
                    if (target.Store.IsOffline || consecutiveFailures >= MaxConsecutiveFailures)
                    {
                        // Sin red o con fallos repetidos no se insiste: lo ya descargado queda y la
                        // siguiente pasada continúa donde se quedó.
                        return new TilePrefetchResult(total, downloaded, skipped, failed);
                    }

                    TimeSpan wait = FailureDelay(consecutiveFailures, interval, target.Store.RetryAfter);
                    if (wait > TimeSpan.Zero)
                        await Delay(wait, ct).ConfigureAwait(false);
                    continue;
                }

                consecutiveFailures = 0;
                downloaded++;
                Report(progress, done, total);
                if (interval > TimeSpan.Zero)
                    await Delay(interval, ct).ConfigureAwait(false);
            }
        }

        progress?.Report(new TilePrefetchProgress(done, total));
        return new TilePrefetchResult(total, downloaded, skipped, failed);
    }

    /// <summary>
    /// Espera tras un fallo: el intervalo normal y, si la respuesta pidió <c>Retry-After</c>, lo que
    /// pida (mayor). A partir de la tercera racha crece en cada intento, con un tope de cinco minutos.
    /// </summary>
    private static TimeSpan FailureDelay(int consecutiveFailures, TimeSpan interval, TimeSpan? retryAfter)
    {
        TimeSpan wait = retryAfter is { } retry && retry > interval ? retry : interval;
        if (consecutiveFailures < BackoffAfterFailures)
            return wait;

        long factor = 1L << Math.Min(consecutiveFailures - BackoffAfterFailures + 1, 10);
        long ticks = wait.Ticks * factor;
        return ticks >= MaxFailureDelay.Ticks ? MaxFailureDelay : TimeSpan.FromTicks(ticks);
    }

    private static void Report(IProgress<TilePrefetchProgress>? progress, int done, int total)
    {
        if (progress is not null && (done % ProgressEvery == 0 || done == total))
            progress.Report(new TilePrefetchProgress(done, total));
    }

    private static bool IsValid(GeoPoint point) =>
        !double.IsNaN(point.Lat) && !double.IsNaN(point.Lon)
        && point.Lat is >= -90 and <= 90
        && point.Lon is >= -180 and <= 180;
}
