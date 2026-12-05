namespace Argos.Transcriber;

/// <summary>Un tramo con voz, en tiempo del audio original.</summary>
public sealed record SpeechSpan(TimeSpan Start, TimeSpan End);

/// <summary>Parámetros del detector de voz.</summary>
internal sealed record VadOptions(float Threshold, TimeSpan MinSpeech, TimeSpan MinSilence, TimeSpan SpeechPadding)
{
    /// <summary>Valores por defecto pensados para entrevistas con pausas largas.</summary>
    public static VadOptions Default { get; } = new(
        0.5f,
        TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromMilliseconds(150));
}
