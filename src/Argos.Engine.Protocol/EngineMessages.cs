using System.Text.Json.Serialization;

namespace Argos.Engine.Protocol;

/// <summary>Rectángulo normalizado [0,1] sobre la imagen orientada.</summary>
public readonly record struct WireRect(double X, double Y, double W, double H);

/// <summary>Petición del protocolo. Cada una lleva un id único por conexión.</summary>
public abstract record EngineRequest(long Id);

public sealed record InfoRequest(long Id) : EngineRequest(Id);

public sealed record FacesRequest(long Id, string Path, int Orientation, int MinFacePx) : EngineRequest(Id);

public sealed record EmbedFacesRequest(long Id, string Path, int Orientation, IReadOnlyList<WireRect> Rects) : EngineRequest(Id);

public sealed record ImageVectorRequest(long Id, string Path, int Orientation) : EngineRequest(Id);

public sealed record TextVectorRequest(long Id, string Text) : EngineRequest(Id);

public sealed record ShutdownRequest(long Id) : EngineRequest(Id);

/// <summary>Respuesta del protocolo. Lleva el mismo id y el indicador ok.</summary>
public abstract record EngineResponse(long Id, bool Ok, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error);

public sealed record InfoResponse(long Id, string FaceModelId, string? ImageTextModelId, string Device, int ProtocolVersion)
    : EngineResponse(Id, true, null);

/// <summary>Cara detectada: rectángulo, confianza, 10 landmarks normalizados, vector y recorte JPEG.</summary>
public sealed record DetectedFace(WireRect Rect, double Score, double[] Landmarks, float[] Vector, byte[] Crop);

public sealed record FacesResponse(long Id, IReadOnlyList<DetectedFace> Faces) : EngineResponse(Id, true, null);

/// <summary>Cara incrustada: vector y recorte, nulos si no se pudo.</summary>
public sealed record EmbeddedFace(float[]? Vector, byte[]? Crop);

public sealed record EmbedFacesResponse(long Id, IReadOnlyList<EmbeddedFace> Items) : EngineResponse(Id, true, null);

public sealed record VectorResponse(long Id, float[] Vector) : EngineResponse(Id, true, null);

public sealed record ErrorResponse(long Id, string Message) : EngineResponse(Id, false, Message);

public sealed record ShutdownResponse(long Id) : EngineResponse(Id, true, null);
