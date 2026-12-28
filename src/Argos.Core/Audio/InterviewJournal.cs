using System.IO;
using System.Globalization;
using System.Text.Json;

namespace Argos.Core.Audio;

/// <summary>Anotación de una foto en el diario de una entrevista.</summary>
public sealed record InterviewPhotoEvent(long Ms, long? PhotoId, string? RelPath);

/// <summary>Contenido leído del diario de una entrevista.</summary>
public sealed record InterviewJournalData(
    IReadOnlyList<InterviewPhotoEvent> Photos,
    long? StopMs);

/// <summary>
/// Diario `.jsonl` de una grabación de entrevista: una línea JSON por evento, escrita y vaciada
/// a disco al momento para que un corte no pierda lo ya anotado.
/// </summary>
public static class InterviewJournal
{
    /// <summary>Anota el comienzo de la grabación y el formato del WAV.</summary>
    public static void WriteStart(string path, WaveFormatInfo format, DateTimeOffset utc)
    {
        ArgumentNullException.ThrowIfNull(format);

        Append(path, writer =>
        {
            writer.WriteString("t", "start");
            writer.WriteString("utc", utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("sampleRate", format.SampleRate);
            writer.WriteNumber("channels", format.Channels);
            writer.WriteNumber("bits", format.BitsPerSample);
        });
    }

    /// <summary>Anota un cambio de foto con su desplazamiento en el audio.</summary>
    public static void WritePhoto(string path, long ms, long? photoId, string? relPath)
    {
        Append(path, writer =>
        {
            writer.WriteString("t", "photo");
            writer.WriteNumber("ms", Math.Max(0, ms));
            if (photoId is long id)
                writer.WriteNumber("photoId", id);
            else
                writer.WriteNull("photoId");
            if (relPath is null)
                writer.WriteNull("relPath");
            else
                writer.WriteString("relPath", relPath);
        });
    }

    /// <summary>Anota el final de la grabación.</summary>
    public static void WriteStop(string path, long ms)
    {
        Append(path, writer =>
        {
            writer.WriteString("t", "stop");
            writer.WriteNumber("ms", Math.Max(0, ms));
        });
    }

    /// <summary>Lee el diario; una línea incompleta o ilegible se ignora.</summary>
    public static InterviewJournalData Read(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException("No se encuentra el diario de la grabación.", path);

        long? stopMs = null;
        var photos = new List<InterviewPhotoEvent>();

        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                if (!root.TryGetProperty("t", out JsonElement typeElement))
                    continue;

                switch (typeElement.GetString())
                {
                    case "start":
                        break;

                    case "photo":
                        long ms = root.TryGetProperty("ms", out JsonElement msElement) ? msElement.GetInt64() : 0;
                        long? photoId = null;
                        if (root.TryGetProperty("photoId", out JsonElement idElement)
                            && idElement.ValueKind == JsonValueKind.Number)
                        {
                            photoId = idElement.GetInt64();
                        }
                        string? relPath = root.TryGetProperty("relPath", out JsonElement pathElement)
                            && pathElement.ValueKind == JsonValueKind.String
                            ? pathElement.GetString()
                            : null;
                        photos.Add(new InterviewPhotoEvent(ms, photoId, relPath));
                        break;

                    case "stop":
                        stopMs = root.TryGetProperty("ms", out JsonElement stopElement) ? stopElement.GetInt64() : 0;
                        break;
                }
            }
            catch (JsonException)
            {
                // La última línea puede quedar a medias si se cortó la luz: se ignora.
            }
        }

        return new InterviewJournalData(photos, stopMs);
    }

    private static void Append(string path, Action<Utf8JsonWriter> write)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        stream.Flush(flushToDisk: true);
    }
}
