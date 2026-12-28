using System.IO;
using System.Text.Json.Serialization;

namespace Argos.Core.Settings;

/// <summary>Rutas y tiempos del transcriptor. Las rutas por defecto cuelgan de la carpeta de Argos.</summary>
public sealed record TranscriberSettings
{
    /// <summary>Nombre del ejecutable del transcriptor.</summary>
    public const string ExecutableFileName = "argos-transcriber.exe";

    /// <summary>Nombre del modelo principal de Whisper.</summary>
    public const string ModelFileName = "ggml-large-v3.bin";

    /// <summary>Nombre del modelo de detección de voz.</summary>
    public const string VadModelFileName = "ggml-silero-v6.2.0.bin";

    /// <summary>Idioma fijo de las transcripciones (decisión de diseño).</summary>
    public const string DefaultLanguage = "es";

    /// <summary>URL desde la que se descarga el modelo principal.</summary>
    public const string DefaultModelUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3.bin";

    /// <summary>Tamaño en bytes del modelo principal (3,1 GB).</summary>
    public const long DefaultModelSize = 3_095_033_483;

    /// <summary>Huella SHA-256 del modelo principal publicada por el autor.</summary>
    public const string DefaultModelSha256 =
        "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2";

    /// <summary>Ejecutable del transcriptor; null usa el valor por defecto.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutablePath { get; init; }

    /// <summary>Modelo principal de Whisper; null usa el valor por defecto.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelPath { get; init; }

    /// <summary>Modelo Silero de detección de voz; null usa el valor por defecto.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VadModelPath { get; init; }

    /// <summary>URL de descarga del modelo principal.</summary>
    public string ModelUrl { get; init; } = DefaultModelUrl;

    /// <summary>Tamaño esperado del modelo principal, en bytes.</summary>
    public long ModelSize { get; init; } = DefaultModelSize;

    /// <summary>Huella SHA-256 esperada del modelo principal.</summary>
    public string ModelSha256 { get; init; } = DefaultModelSha256;

    /// <summary>Ventana para medir la velocidad de la descarga y cortar una conexión atascada.</summary>
    public TimeSpan StallWindow { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Velocidad media mínima, en bytes por segundo, antes de cortar y reanudar.</summary>
    public double StallMinBytesPerSecond { get; init; } = 1_000_000;

    /// <summary>Reconexiones seguidas sin avanzar antes de dar la descarga por fallida.</summary>
    public int MaxAttempts { get; init; } = 200;

    /// <summary>Idioma de la transcripción.</summary>
    public string Language { get; init; } = DefaultLanguage;

    /// <summary>Tiempo sin progreso tras el que se considera que el proceso no responde.</summary>
    public TimeSpan NoProgressTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Tiempo que se mantiene vivo el proceso sin trabajo antes de cerrarlo.</summary>
    public TimeSpan IdleShutdown { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Carpeta de modelos por defecto: <c>models\whisper</c> junto a Argos.exe.</summary>
    public static string DefaultModelsRoot => Path.Combine(AppContext.BaseDirectory, "models");

    /// <summary>Ruta por defecto del modelo principal.</summary>
    public static string DefaultModelPath() => Path.Combine(DefaultModelsRoot, "whisper", ModelFileName);

    /// <summary>Ruta por defecto del modelo de voz.</summary>
    public static string DefaultVadModelPath() => Path.Combine(DefaultModelsRoot, "whisper", VadModelFileName);

    /// <summary>Ejecutable efectivo: el configurado o el que está junto a Argos.exe.</summary>
    [JsonIgnore]
    public string ResolvedExecutablePath => string.IsNullOrWhiteSpace(ExecutablePath)
        ? Path.Combine(AppContext.BaseDirectory, ExecutableFileName)
        : ExecutablePath;

    /// <summary>Modelo principal efectivo: el configurado o el de models\whisper.</summary>
    [JsonIgnore]
    public string ResolvedModelPath => string.IsNullOrWhiteSpace(ModelPath) ? DefaultModelPath() : ModelPath;

    /// <summary>Modelo de voz efectivo: el configurado o el de models\whisper.</summary>
    [JsonIgnore]
    public string ResolvedVadModelPath => string.IsNullOrWhiteSpace(VadModelPath) ? DefaultVadModelPath() : VadModelPath;
}
