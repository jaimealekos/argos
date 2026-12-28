namespace Argos.Transcriber.Protocol;

/// <summary>Petición al transcriptor. Cada una lleva un id único por conexión.</summary>
public abstract record TranscriberRequest(long Id);

/// <summary>Pide el modelo cargado y el dispositivo que usa.</summary>
public sealed record InfoRequest(long Id) : TranscriberRequest(Id);

/// <summary>Pide transcribir un fichero de audio en el idioma indicado.</summary>
public sealed record TranscribeRequest(long Id, string Path, string Language) : TranscriberRequest(Id);

/// <summary>Cancela la transcripción con el id indicado.</summary>
public sealed record CancelRequest(long Id, long Target) : TranscriberRequest(Id);

/// <summary>Pide al transcriptor que termine.</summary>
public sealed record ShutdownRequest(long Id) : TranscriberRequest(Id);

/// <summary>Respuesta del transcriptor.</summary>
public abstract record TranscriberResponse(long Id, bool Ok, string? Error);

/// <summary>Modelo y dispositivo que usa el transcriptor.</summary>
public sealed record InfoResponse(long Id, string Model, string Device) : TranscriberResponse(Id, true, null);

/// <summary>Segmento transcrito en milisegundos del audio original.</summary>
public sealed record WireTranscriptSegment(int StartMs, int EndMs, string Text);

/// <summary>Avanza la transcripción en curso; <see cref="Progress"/> va de 0 a 1.</summary>
public sealed record ProgressResponse(long Id, double Progress) : TranscriberResponse(Id, true, null);

/// <summary>Transcripción terminada. Sin voz, <see cref="Segments"/> va vacío y <see cref="NoSpeech"/> es true.</summary>
public sealed record TranscribedResponse(long Id, IReadOnlyList<WireTranscriptSegment> Segments, bool NoSpeech)
    : TranscriberResponse(Id, true, null);

/// <summary>Confirmación de una operación sin datos (cancelar o apagar).</summary>
public sealed record AckResponse(long Id) : TranscriberResponse(Id, true, null);

/// <summary>La petición falló; el mensaje explica qué pasó.</summary>
public sealed record ErrorResponse(long Id, string Message) : TranscriberResponse(Id, false, Message);
