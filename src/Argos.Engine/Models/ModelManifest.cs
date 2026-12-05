using System.IO;
using System.Text.Json;

namespace Argos.Engine.Models;

/// <summary>
/// Manifiesto de un modelo (<c>models/&lt;id&gt;/manifest.json</c>). El campo <c>kind</c>
/// decide la clase que lo implementa.
/// </summary>
public sealed class ModelManifest
{
    public required string Id { get; init; }

    public required string Kind { get; init; }

    /// <summary>Clase alternativa opcional para el futuro.</summary>
    public string? Impl { get; init; }

    public string? File { get; init; }

    public string? VisionFile { get; init; }

    public string? TextFile { get; init; }

    public string? TokenizerFile { get; init; }

    public int InputSize { get; init; }

    /// <summary>
    /// Lado de entrada del detector al buscar los puntos de una cara ya conocida, dentro de su
    /// recorte (ver <c>DetectRegion</c>). Por defecto 640: el recorte es pequeño y a 1280 la cara
    /// queda tan grande que los puntos salen peor (tarea 42).
    /// </summary>
    public int RegionInputSize { get; init; } = 640;

    public float[] Mean { get; init; } = [];

    public float[] Std { get; init; } = [];

    public string ChannelOrder { get; init; } = "RGB";

    /// <summary>Divisor aplicado a los píxeles antes de normalizar (por ejemplo 255).</summary>
    public float Scale { get; init; } = 1f;

    public int MaxTokens { get; init; } = 128;

    public int Dim { get; init; }

    public float ScoreThreshold { get; init; }

    public float NmsThreshold { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ModelManifest Load(string path) => Parse(System.IO.File.ReadAllText(path));

    internal static ModelManifest Parse(string json)
    {
        var manifest = JsonSerializer.Deserialize<ModelManifest>(json, Options)
            ?? throw new InvalidDataException("El manifiesto está vacío.");
        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            throw new InvalidDataException("El manifiesto no declara 'id'.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Kind))
        {
            throw new InvalidDataException("El manifiesto no declara 'kind'.");
        }

        return manifest;
    }
}
