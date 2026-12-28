using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Argos.Engine.Protocol;

/// <summary>
/// Códec de una línea JSON por mensaje entre Core y el motor de IA.
/// Los vectores viajan como float32 little-endian en Base64 y los byte[] como Base64.
/// </summary>
public static class WireCodec
{
    public const int ProtocolVersion = 1;

    private const int PreviewLength = 200;

    private const int LandmarkCount = 10;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new FloatVectorConverter() },
    };

    public static string EncodeRequest(EngineRequest r)
    {
        var node = JsonSerializer.SerializeToNode(r, r.GetType(), Options)!.AsObject();
        node["op"] = OpOf(r);
        return node.ToJsonString(Options);
    }

    public static string EncodeResponse(EngineResponse r)
        => JsonSerializer.Serialize(r, r.GetType(), Options);

    public static string EncodeVector(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        for (var i = 0; i < v.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), v[i]);
        }

        return Convert.ToBase64String(bytes);
    }

    public static float[] DecodeVector(string b64)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            throw new ProtocolException("Vector no válido: la cadena no es Base64.");
        }

        if (bytes.Length % sizeof(float) != 0)
        {
            throw new ProtocolException(
                $"Vector no válido: {bytes.Length} bytes no es múltiplo de {sizeof(float)}.");
        }

        var v = new float[bytes.Length / sizeof(float)];
        for (var i = 0; i < v.Length; i++)
        {
            v[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        }

        return v;
    }

    public static string OpOf(EngineRequest r) => r switch
    {
        InfoRequest => "info",
        FacesRequest => "faces",
        EmbedFacesRequest => "embedFaces",
        ImageVectorRequest => "imageVector",
        TextVectorRequest => "textVector",
        ShutdownRequest => "shutdown",
        _ => throw new ArgumentException($"Petición desconocida: {r.GetType().Name}", nameof(r)),
    };

    public static EngineRequest DecodeRequest(string line)
    {
        using var doc = Parse(line);
        var root = doc.RootElement;
        RequireObject(root, line);
        var id = ReadId(root, line);
        RequireString(root, "op", line, out var op);

        return op switch
        {
            "info" => new InfoRequest(id),
            "faces" => new FacesRequest(id, ReadString(root, "path", line), ReadOrientation(root, line), ReadInt(root, "minFacePx", line)),
            "embedFaces" => new EmbedFacesRequest(id, ReadString(root, "path", line), ReadOrientation(root, line), ReadRects(root, line)),
            "imageVector" => new ImageVectorRequest(id, ReadString(root, "path", line), ReadOrientation(root, line)),
            "textVector" => new TextVectorRequest(id, ReadString(root, "text", line)),
            "shutdown" => new ShutdownRequest(id),
            _ => throw Invalid($"op desconocida '{op}'", line),
        };
    }

    public static EngineResponse DecodeResponse(string line, string op)
    {
        using var doc = Parse(line);
        var root = doc.RootElement;
        RequireObject(root, line);
        var id = ReadId(root, line);
        if (!root.TryGetProperty("ok", out var ok))
        {
            throw Invalid("falta el campo 'ok'", line);
        }

        if (ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Invalid("el campo 'ok' tiene un tipo incorrecto", line);
        }

        if (!ok.GetBoolean())
        {
            if (!root.TryGetProperty("error", out var error))
            {
                throw Invalid("falta el campo 'error'", line);
            }

            if (error.ValueKind != JsonValueKind.String)
            {
                throw Invalid("el campo 'error' tiene un tipo incorrecto", line);
            }

            return new ErrorResponse(id, error.GetString()!);
        }

        return op switch
        {
            "info" => new InfoResponse(
                id,
                ReadString(root, "faceModelId", line),
                ReadStringOrNull(root, "imageTextModelId", line),
                ReadString(root, "device", line),
                ReadInt(root, "protocolVersion", line)),
            "faces" => new FacesResponse(id, ReadFaces(root, line)),
            "embedFaces" => new EmbedFacesResponse(id, ReadEmbeddedFaces(root, line)),
            "imageVector" => new VectorResponse(id, ReadRequiredVector(root, "vector", line)),
            "textVector" => new VectorResponse(id, ReadRequiredVector(root, "vector", line)),
            "shutdown" => new ShutdownResponse(id),
            _ => throw Invalid($"op desconocida '{op}'", line),
        };
    }

    private static JsonDocument Parse(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            throw Invalid("no es JSON válido", line);
        }
    }

    private static void RequireObject(JsonElement root, string line)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("no es un objeto JSON", line);
        }
    }

    private static long ReadId(JsonElement root, string line)
    {
        if (!root.TryGetProperty("id", out var id))
        {
            throw Invalid("falta el campo 'id'", line);
        }

        if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var value))
        {
            throw Invalid("el campo 'id' tiene un tipo incorrecto", line);
        }

        if (value <= 0)
        {
            throw Invalid("el campo 'id' debe ser mayor que 0", line);
        }

        return value;
    }

    private static void RequireString(JsonElement root, string name, string line, out string value)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        value = prop.GetString()!;
    }

    private static string ReadString(JsonElement root, string name, string line)
    {
        RequireString(root, name, line, out var value);
        return value;
    }

    private static string? ReadStringOrNull(JsonElement root, string name, string line)
    {
        if (!root.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return prop.GetString();
    }

    private static int ReadInt(JsonElement root, string name, string line)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var value))
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return value;
    }

    private static int ReadOrientation(JsonElement root, string line)
    {
        var value = ReadInt(root, "orientation", line);
        if (value is < 1 or > 8)
        {
            throw Invalid("el campo 'orientation' debe estar entre 1 y 8", line);
        }

        return value;
    }

    private static double ReadNumber(JsonElement element, string name, string line)
    {
        if (!element.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out var value))
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return value;
    }

    private static WireRect ReadRect(JsonElement element, string line)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("el campo 'rect' tiene un tipo incorrecto", line);
        }

        return new WireRect(
            ReadNumber(element, "x", line),
            ReadNumber(element, "y", line),
            ReadNumber(element, "w", line),
            ReadNumber(element, "h", line));
    }

    private static IReadOnlyList<WireRect> ReadRects(JsonElement root, string line)
    {
        if (!root.TryGetProperty("rects", out var rects))
        {
            throw Invalid("falta el campo 'rects'", line);
        }

        if (rects.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("el campo 'rects' tiene un tipo incorrecto", line);
        }

        return rects.EnumerateArray().Select(r => ReadRect(r, line)).ToArray();
    }

    private static IReadOnlyList<DetectedFace> ReadFaces(JsonElement root, string line)
    {
        if (!root.TryGetProperty("faces", out var faces))
        {
            throw Invalid("falta el campo 'faces'", line);
        }

        if (faces.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("el campo 'faces' tiene un tipo incorrecto", line);
        }

        var result = new List<DetectedFace>();
        foreach (var face in faces.EnumerateArray())
        {
            if (face.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("el campo 'faces' contiene un elemento de tipo incorrecto", line);
            }

            if (!face.TryGetProperty("rect", out var rect))
            {
                throw Invalid("falta el campo 'rect'", line);
            }

            if (!face.TryGetProperty("score", out var scoreProp))
            {
                throw Invalid("falta el campo 'score'", line);
            }

            if (scoreProp.ValueKind != JsonValueKind.Number || !scoreProp.TryGetDouble(out var score))
            {
                throw Invalid("el campo 'score' tiene un tipo incorrecto", line);
            }

            var landmarks = ReadLandmarks(face, line);
            var vector = ReadRequiredVector(face, "vector", line);
            var crop = ReadRequiredBytes(face, "crop", line);

            result.Add(new DetectedFace(ReadRect(rect, line), score, landmarks, vector, crop));
        }

        return result;
    }

    private static double[] ReadLandmarks(JsonElement face, string line)
    {
        if (!face.TryGetProperty("landmarks", out var landmarks))
        {
            throw Invalid("falta el campo 'landmarks'", line);
        }

        if (landmarks.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("el campo 'landmarks' tiene un tipo incorrecto", line);
        }

        var values = new List<double>();
        foreach (var landmark in landmarks.EnumerateArray())
        {
            if (landmark.ValueKind != JsonValueKind.Number || !landmark.TryGetDouble(out var value))
            {
                throw Invalid("el campo 'landmarks' tiene un tipo incorrecto", line);
            }

            values.Add(value);
        }

        if (values.Count != LandmarkCount)
        {
            throw Invalid("el campo 'landmarks' debe tener 10 números", line);
        }

        return values.ToArray();
    }

    private static IReadOnlyList<EmbeddedFace> ReadEmbeddedFaces(JsonElement root, string line)
    {
        if (!root.TryGetProperty("items", out var items))
        {
            throw Invalid("falta el campo 'items'", line);
        }

        if (items.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("el campo 'items' tiene un tipo incorrecto", line);
        }

        var result = new List<EmbeddedFace>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("el campo 'items' contiene un elemento de tipo incorrecto", line);
            }

            var vector = ReadNullableVector(item, "vector", line);
            var crop = ReadNullableBytes(item, "crop", line);
            result.Add(new EmbeddedFace(vector, crop));
        }

        return result;
    }

    private static float[] ReadRequiredVector(JsonElement element, string name, string line)
    {
        if (!element.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return DecodeVectorField(prop.GetString()!, name, line);
    }

    private static byte[] ReadRequiredBytes(JsonElement element, string name, string line)
    {
        if (!element.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return DecodeBase64Field(prop.GetString()!, name, line);
    }

    private static float[]? ReadNullableVector(JsonElement element, string name, string line)
    {
        if (!element.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return DecodeVectorField(prop.GetString()!, name, line);
    }

    private static byte[]? ReadNullableBytes(JsonElement element, string name, string line)
    {
        if (!element.TryGetProperty(name, out var prop))
        {
            throw Invalid($"falta el campo '{name}'", line);
        }

        if (prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"el campo '{name}' tiene un tipo incorrecto", line);
        }

        return DecodeBase64Field(prop.GetString()!, name, line);
    }

    private static float[] DecodeVectorField(string b64, string name, string line)
    {
        try
        {
            return DecodeVector(b64);
        }
        catch (ProtocolException)
        {
            throw Invalid($"el campo '{name}' no es un vector válido", line);
        }
    }

    private static byte[] DecodeBase64Field(string b64, string name, string line)
    {
        try
        {
            return Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            throw Invalid($"el campo '{name}' no es Base64 válido", line);
        }
    }

    private static ProtocolException Invalid(string reason, string line)
        => new($"Mensaje del motor no válido: {reason}. Línea: {Preview(line)}");

    private static string Preview(string line)
        => line.Length <= PreviewLength ? line : line[..PreviewLength];

    private sealed class FloatVectorConverter : JsonConverter<float[]>
    {
        public override float[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException(
                "Los vectores se decodifican con WireCodec.DecodeVector; el convertidor solo escribe.");

        public override void Write(Utf8JsonWriter writer, float[] value, JsonSerializerOptions options)
            => writer.WriteStringValue(EncodeVector(value));
    }
}
