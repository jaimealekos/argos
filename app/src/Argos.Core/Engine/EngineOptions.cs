namespace Argos.Core.Engine;

/// <summary>
/// Configuración del cliente del motor. <see cref="RequestTimeout"/> nulo significa
/// 120 segundos; <see cref="MaxInFlight"/> limita las peticiones simultáneas.
/// </summary>
public sealed record EngineOptions(
    string ExecutablePath,
    string ModelsPath,
    bool ForceCpu = false,
    bool Fake = false,
    TimeSpan? RequestTimeout = null,
    int MaxInFlight = 8);

/// <summary>Información del motor: identificadores de modelo y dispositivo.</summary>
public sealed record EngineInfo(string FaceModelId, string? ImageTextModelId, string Device);
