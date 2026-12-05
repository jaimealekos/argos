using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argos.Transcriber.Protocol;

/// <summary>Códec del protocolo de una línea JSON por mensaje del transcriptor.</summary>
public static class TranscriberWireCodec
{
    /// <summary>Versión del protocolo del transcriptor.</summary>
    public const int ProtocolVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Codifica una petición en una línea JSON sin salto de línea.</summary>
    public static string EncodeRequest(TranscriberRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        object payload = request switch
        {
            InfoRequest info => new { info.Id, Op = "info" },
            TranscribeRequest transcribe => new
            {
                transcribe.Id,
                Op = "transcribe",
                transcribe.Path,
                transcribe.Language,
            },
            CancelRequest cancel => new { cancel.Id, Op = "cancel", cancel.Target },
            ShutdownRequest shutdown => new { shutdown.Id, Op = "shutdown" },
            _ => throw new ArgumentOutOfRangeException(nameof(request), "Petición desconocida."),
        };

        return JsonSerializer.Serialize(payload, Options);
    }

    /// <summary>Decodifica una petición; lanza <see cref="ProtocolException"/> si la línea no es válida.</summary>
    public static TranscriberRequest DecodeRequest(string line)
    {
        using JsonDocument document = ParseObject(line);
        JsonElement root = document.RootElement;
        long id = ReadId(root, line);
        string op = ReadString(root, "op", line);

        return op switch
        {
            "info" => new InfoRequest(id),
            "transcribe" => new TranscribeRequest(id, ReadString(root, "path", line),
                ReadString(root, "language", line)),
            "cancel" => new CancelRequest(id, ReadInt64(root, "target", line)),
            "shutdown" => new ShutdownRequest(id),
            _ => throw new ProtocolException($"Operación desconocida «{op}».", line),
        };
    }

    /// <summary>Codifica una respuesta en una línea JSON sin salto de línea.</summary>
    public static string EncodeResponse(TranscriberResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        object payload = response switch
        {
            InfoResponse info => new { info.Id, Ok = true, info.Model, info.Device },
            ProgressResponse progress => new { progress.Id, progress.Progress },
            TranscribedResponse transcribed => new
            {
                transcribed.Id,
                Ok = true,
                transcribed.Segments,
                transcribed.NoSpeech,
            },
            AckResponse ack => new { ack.Id, Ok = true },
            ErrorResponse error => new { error.Id, Ok = false, Error = error.Message },
            _ => throw new ArgumentOutOfRangeException(nameof(response), "Respuesta desconocida."),
        };

        return JsonSerializer.Serialize(payload, Options);
    }

    /// <summary>Decodifica una respuesta de la operación <paramref name="op"/>.</summary>
    public static TranscriberResponse DecodeResponse(string line, string op)
    {
        using JsonDocument document = ParseObject(line);
        JsonElement root = document.RootElement;
        long id = ReadId(root, line);

        if (root.TryGetProperty("progress", out JsonElement progress))
        {
            if (!progress.TryGetDouble(out double fraction))
                throw new ProtocolException("El progreso no es un número.", line);

            return new ProgressResponse(id, fraction);
        }

        if (!root.TryGetProperty("ok", out JsonElement ok) ||
            ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ProtocolException("Falta 'ok'.", line);

        if (!ok.GetBoolean())
        {
            string message = root.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind == JsonValueKind.String
                ? error.GetString() ?? string.Empty
                : "El transcriptor falló sin detalle.";
            return new ErrorResponse(id, message);
        }

        return op switch
        {
            "info" => new InfoResponse(id, ReadString(root, "model", line), ReadString(root, "device", line)),
            "transcribe" => new TranscribedResponse(id, ReadSegments(root, line),
                root.TryGetProperty("noSpeech", out JsonElement noSpeech) && noSpeech.ValueKind == JsonValueKind.True),
            "cancel" or "shutdown" => new AckResponse(id),
            _ => throw new ProtocolException($"Operación desconocida «{op}».", line),
        };
    }

    /// <summary>Nombre de la operación de una petición.</summary>
    public static string OpOf(TranscriberRequest request) => request switch
    {
        InfoRequest => "info",
        TranscribeRequest => "transcribe",
        CancelRequest => "cancel",
        ShutdownRequest => "shutdown",
        _ => throw new ArgumentOutOfRangeException(nameof(request), "Petición desconocida."),
    };

    private static JsonDocument ParseObject(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            throw new ProtocolException("La línea está vacía.", line ?? string.Empty);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            throw new ProtocolException($"No es JSON válido ({ex.Message}).", line);
        }

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new ProtocolException("No es un objeto JSON.", line);
        }

        return document;
    }

    private static long ReadId(JsonElement root, string line)
    {
        if (!root.TryGetProperty("id", out JsonElement id) || !id.TryGetInt64(out long value))
            throw new ProtocolException("Falta 'id'.", line);
        if (value <= 0)
            throw new ProtocolException("El 'id' debe ser mayor que cero.", line);
        return value;
    }

    private static string ReadString(JsonElement root, string name, string line)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            throw new ProtocolException($"Falta '{name}'.", line);
        return value.GetString() ?? string.Empty;
    }

    private static long ReadInt64(JsonElement root, string name, string line)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || !value.TryGetInt64(out long number))
            throw new ProtocolException($"Falta '{name}'.", line);
        return number;
    }

    private static IReadOnlyList<WireTranscriptSegment> ReadSegments(JsonElement root, string line)
    {
        if (!root.TryGetProperty("segments", out JsonElement segments) ||
            segments.ValueKind != JsonValueKind.Array)
            throw new ProtocolException("Falta 'segments'.", line);

        var result = new List<WireTranscriptSegment>(segments.GetArrayLength());
        foreach (JsonElement segment in segments.EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object ||
                !segment.TryGetProperty("startMs", out JsonElement start) || !start.TryGetInt32(out int startMs) ||
                !segment.TryGetProperty("endMs", out JsonElement end) || !end.TryGetInt32(out int endMs) ||
                !segment.TryGetProperty("text", out JsonElement text) || text.ValueKind != JsonValueKind.String)
                throw new ProtocolException("Segmento de transcripción no válido.", line);

            result.Add(new WireTranscriptSegment(startMs, endMs, text.GetString() ?? string.Empty));
        }

        return result;
    }
}
