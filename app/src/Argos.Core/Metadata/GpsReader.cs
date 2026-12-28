using System.Globalization;
using System.IO;
using System.Text.Json;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Metadata;

/// <summary>Avance de la lectura de GPS: fotos procesadas y total.</summary>
public sealed record GpsProgress(int Done, int Total);

/// <summary>
/// Lee latitud y longitud de las fotos con ExifTool, en tandas de 200 ficheros, y las guarda en
/// el catálogo. Un fichero ilegible queda con `gps_state = 2` y la lectura sigue.
/// </summary>
public sealed class GpsReader
{
    private const int BatchSize = 200;
    private const int StateRead = 1;
    private const int StateError = 2;

    private readonly CollectionSession _session;
    private readonly IExifTool _exifTool;

    /// <summary>Crea el lector sobre una colección abierta.</summary>
    public GpsReader(CollectionSession session, IExifTool exifTool)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _exifTool = exifTool ?? throw new ArgumentNullException(nameof(exifTool));
    }

    /// <summary>Lee el GPS de las fotos con `gps_state = 0`. Devuelve cuántas tienen coordenadas.</summary>
    public Task<int> ReadPendingAsync(IProgress<GpsProgress>? progress, CancellationToken ct)
    {
        if (_session.ReadOnly)
            return Task.FromResult(0);

        IReadOnlyList<long> ids;
        lock (CatalogGate.Lock)
            ids = _session.Db.Catalog.GetPhotosWithoutGps();
        return ReadAsync(ids, progress, ct);
    }

    /// <summary>Lee el GPS de las fotos indicadas. Devuelve cuántas tienen coordenadas.</summary>
    public async Task<int> ReadAsync(IReadOnlyCollection<long> photoIds, IProgress<GpsProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        if (_session.ReadOnly || photoIds.Count == 0)
            return 0;

        long[] ids = photoIds.Distinct().ToArray();
        var photos = new List<(long Id, string Path)>(ids.Length);
        lock (CatalogGate.Lock)
        {
            foreach (long id in ids)
            {
                Photo? photo = _session.Db.Catalog.GetPhoto(id);
                if (photo is null || photo.Missing)
                    continue;
                photos.Add((id, RelPath.ToAbsolute(_session.RootPath, photo.RelPath)));
            }
        }

        int total = photos.Count;
        int done = 0;
        int withGps = 0;
        for (int start = 0; start < photos.Count; start += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(BatchSize, photos.Count - start);
            List<(long Id, string Path)> batch = photos.GetRange(start, count);
            withGps += await ReadBatchAsync(batch, ct).ConfigureAwait(false);
            done += count;
            progress?.Report(new GpsProgress(done, total));
        }

        return withGps;
    }

    private async Task<int> ReadBatchAsync(List<(long Id, string Path)> batch, CancellationToken ct)
    {
        try
        {
            string output = await ExecuteAsync(batch, ct).ConfigureAwait(false);
            return Apply(batch, output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ExifToolException or JsonException)
        {
            // Una orden con un fichero ilegible falla entera: se repite uno a uno para no perder
            // las coordenadas de los demás y dejar el culpable con gps_state = 2.
            return await ReadOneByOneAsync(batch, ct).ConfigureAwait(false);
        }
    }

    private async Task<int> ReadOneByOneAsync(List<(long Id, string Path)> batch, CancellationToken ct)
    {
        int withGps = 0;
        foreach ((long id, string path) in batch)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string output = await ExecuteAsync(new List<(long, string)> { (id, path) }, ct).ConfigureAwait(false);
                withGps += Apply(new List<(long, string)> { (id, path) }, output);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is ExifToolException or JsonException)
            {
                SetGpsState(id, StateError, null, null);
            }
        }

        return withGps;
    }

    private Task<string> ExecuteAsync(List<(long Id, string Path)> batch, CancellationToken ct)
    {
        var args = new List<string>
        {
            "-n", "-json",
            "-GPSLatitude", "-GPSLongitude",
            "-GPSLatitudeRef", "-GPSLongitudeRef",
            "-File:*",
            "-charset", "filename=utf8",
            "-m",
        };
        foreach ((_, string path) in batch)
            args.Add(path);
        return _exifTool.ExecuteAsync(args, ct);
    }

    private int Apply(List<(long Id, string Path)> batch, string output)
    {
        Dictionary<string, (double? Lat, double? Lon, bool Error)> found = Parse(output);
        int withGps = 0;
        var updates = new List<(long Id, double? Lat, double? Lon, bool Error)>(batch.Count);

        foreach ((long id, string path) in batch)
        {
            string key = Normalize(path);
            if (!found.TryGetValue(key, out (double? Lat, double? Lon, bool Error) value) || value.Error)
            {
                updates.Add((id, null, null, true));
                continue;
            }

            if (value.Lat is double lat && value.Lon is double lon)
            {
                updates.Add((id, lat, lon, false));
                withGps++;
            }
            else
            {
                updates.Add((id, null, null, false));
            }
        }

        lock (CatalogGate.Lock)
        {
            using var _ = _session.Db.SuspendMetadataTracking();
            foreach ((long id, double? lat, double? lon, bool error) in updates)
            {
                if (error)
                    _session.Db.Catalog.SetGpsState(id, StateError);
                else if (lat is not null && lon is not null)
                    _session.Db.Catalog.SetLocation(id, lat, lon);
                else
                    _session.Db.Catalog.SetGpsState(id, StateRead);
            }
        }

        return withGps;
    }

    private void SetGpsState(long id, int state, double? lat, double? lon)
    {
        lock (CatalogGate.Lock)
        {
            using var _ = _session.Db.SuspendMetadataTracking();
            _session.Db.Catalog.SetGpsState(id, state, lat, lon);
        }
    }

    private static Dictionary<string, (double? Lat, double? Lon, bool Error)> Parse(string output)
    {
        var result = new Dictionary<string, (double?, double?, bool)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output))
            return result;

        using JsonDocument document = JsonDocument.Parse(output);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return result;

        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("SourceFile", out JsonElement source) ||
                source.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string key = Normalize(source.GetString()!);
            int properties = 0;
            foreach (JsonProperty _ in item.EnumerateObject())
                properties++;
            if (properties <= 1)
            {
                result[key] = (null, null, true);
                continue;
            }

            double? lat = Number(item, "GPSLatitude");
            double? lon = Number(item, "GPSLongitude");
            string? latRef = Text(item, "GPSLatitudeRef");
            string? lonRef = Text(item, "GPSLongitudeRef");

            if (lat is not double latitude || lon is not double longitude)
            {
                result[key] = (null, null, false);
                continue;
            }

            latitude = Signed(latitude, latRef, negativeWhen: "S");
            longitude = Signed(longitude, lonRef, negativeWhen: "W");

            bool valid = latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180
                && !(latitude == 0 && longitude == 0);
            result[key] = valid ? (latitude, longitude, false) : (null, null, false);
        }

        return result;
    }

    private static double? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
            return number;
        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return number;
        }
        return null;
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// ExifTool con `-n` ya devuelve el signo aplicado; si aún viene positivo, se aplica la
    /// referencia. Una referencia positiva nunca deja el valor en negativo.
    /// </summary>
    private static double Signed(double value, string? reference, string negativeWhen)
    {
        bool negative = string.Equals(reference, negativeWhen, StringComparison.OrdinalIgnoreCase);
        if (negative)
            return value > 0 ? -value : value;
        return value < 0 ? -value : value;
    }

    private static string Normalize(string path) => Path.GetFullPath(path).Replace('\\', '/');
}
