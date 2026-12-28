namespace Argos.Transcriber.Speech;

/// <summary>Formato interno de Whisper: PCM float, mono, 16 kHz.</summary>
public static class AudioFormat
{
    /// <summary>Muestras por segundo.</summary>
    public const int SampleRate = 16000;

    /// <summary>Marca de tiempo por muestra.</summary>
    public const long TicksPerSample = TimeSpan.TicksPerSecond / SampleRate;

    /// <summary>Duración de un número de muestras.</summary>
    public static TimeSpan DurationOf(long sampleCount) => TimeSpan.FromTicks(sampleCount * TicksPerSample);

    /// <summary>Índice de muestra del instante indicado, truncado hacia abajo.</summary>
    public static int SampleIndexOf(TimeSpan time)
    {
        if (time < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(time), "El tiempo no puede ser negativo.");
        return (int)(time.Ticks / TicksPerSample);
    }
}

/// <summary>
/// Audio recortado (solo los tramos con voz, separados por <see cref="Gap"/>) y la tabla
/// que traduce tiempos del audio recortado al original.
/// </summary>
public sealed class SpeechTimeline
{
    /// <summary>Silencio insertado entre dos tramos consecutivos.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(100);

    private static readonly int GapSamples = AudioFormat.SampleIndexOf(Gap);

    private SpeechTimeline(float[] samples, IReadOnlyList<SpeechSpan> spans)
    {
        Samples = samples;
        Spans = spans;
    }

    /// <summary>Muestras recortadas, con <see cref="Gap"/> de ceros entre tramos.</summary>
    public float[] Samples { get; }

    /// <summary>Tramos normalizados y ajustados a las muestras exactas que se copiaron.</summary>
    public IReadOnlyList<SpeechSpan> Spans { get; }

    /// <summary>Construye el audio recortado a partir de los tramos detectados.</summary>
    public static SpeechTimeline Build(float[] samples, IReadOnlyList<SpeechSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(spans);

        var normalized = Normalize(spans, AudioFormat.DurationOf(samples.Length));
        var indices = new List<(int Start, int End)>(normalized.Count);
        foreach (var span in normalized)
        {
            var start = AudioFormat.SampleIndexOf(span.Start);
            var end = Math.Min(AudioFormat.SampleIndexOf(span.End), samples.Length);
            if (end > start)
                indices.Add((start, end));
        }

        if (indices.Count == 0)
            return new SpeechTimeline([], []);

        var total = (indices.Count - 1) * GapSamples;
        foreach (var (start, end) in indices)
            total += end - start;

        var trimmed = new float[total];
        var trimmedSpans = new List<SpeechSpan>(indices.Count);
        var offset = 0;
        for (var i = 0; i < indices.Count; i++)
        {
            if (i > 0)
                offset += GapSamples;

            var (start, end) = indices[i];
            samples.AsSpan(start, end - start).CopyTo(trimmed.AsSpan(offset));
            trimmedSpans.Add(new SpeechSpan(AudioFormat.DurationOf(start), AudioFormat.DurationOf(end)));
            offset += end - start;
        }

        return new SpeechTimeline(trimmed, trimmedSpans);
    }

    /// <summary>Traduce un tiempo del audio recortado al tiempo del audio original.</summary>
    public TimeSpan ToOriginal(TimeSpan trimmedTime)
    {
        if (Spans.Count == 0)
            return trimmedTime > TimeSpan.Zero ? trimmedTime : TimeSpan.Zero;

        if (trimmedTime < TimeSpan.Zero)
            return Spans[0].Start;

        var cursor = TimeSpan.Zero;
        for (var i = 0; i < Spans.Count; i++)
        {
            var start = cursor;
            var end = start + (Spans[i].End - Spans[i].Start);
            if (trimmedTime <= end)
                return Spans[i].Start + (trimmedTime - start);

            var nextStart = end + Gap;
            if (i + 1 < Spans.Count && trimmedTime < nextStart)
                return trimmedTime - end < Gap / 2.0 ? Spans[i].End : Spans[i + 1].Start;

            cursor = nextStart;
        }

        return Spans[^1].End;
    }

    /// <summary>Ordena, recorta al audio, descarta los tramos vacíos y fusiona los que se tocan.</summary>
    internal static IReadOnlyList<SpeechSpan> Normalize(IReadOnlyList<SpeechSpan> spans, TimeSpan duration)
    {
        var ordered = new List<SpeechSpan>(spans.Count);
        foreach (var span in spans)
        {
            var clipped = new SpeechSpan(
                Clamp(span.Start, TimeSpan.Zero, duration),
                Clamp(span.End, TimeSpan.Zero, duration));
            if (clipped.End > clipped.Start)
                ordered.Add(clipped);
        }

        ordered.Sort((left, right) => left.Start.CompareTo(right.Start));

        var merged = new List<SpeechSpan>(ordered.Count);
        foreach (var span in ordered)
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                if (span.End > merged[^1].End)
                    merged[^1] = merged[^1] with { End = span.End };
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) =>
        value < min ? min : value > max ? max : value;
}
