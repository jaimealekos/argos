using System;
using Argos.Transcriber.Speech;
using Xunit;

namespace Argos.Transcriber.Tests;

/// <summary>Conversión de tiempos del audio recortado por voz al audio original.</summary>
public class SpeechTimelineTests
{
    [Fact]
    public void TrimmedTimeMapsBackToTheOriginalSpan()
    {
        var samples = new float[AudioFormat.SampleRate * 5];
        SpeechTimeline timeline = SpeechTimeline.Build(samples,
            new[] { new SpeechSpan(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)) });

        Assert.Equal(1 * AudioFormat.SampleRate, timeline.Samples.Length);
        Assert.Equal(1.25, timeline.ToOriginal(TimeSpan.FromMilliseconds(250)).TotalSeconds, 3);
        Assert.Equal(2, timeline.ToOriginal(TimeSpan.FromSeconds(5)).TotalSeconds, 3);
    }

    [Fact]
    public void TwoSpansKeepAOriginalGapOutOfTheTrimmedAudio()
    {
        var samples = new float[AudioFormat.SampleRate * 6];
        SpeechTimeline timeline = SpeechTimeline.Build(samples, new[]
        {
            new SpeechSpan(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)),
            new SpeechSpan(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5)),
        });

        int spanSamples = AudioFormat.SampleRate * 2 + AudioFormat.SampleIndexOf(SpeechTimeline.Gap);
        Assert.Equal(spanSamples, timeline.Samples.Length);
        Assert.Equal(4.4, timeline.ToOriginal(TimeSpan.FromSeconds(1.5)).TotalSeconds, 3);
    }

    [Fact]
    public void OverlappingSpansAreMergedAndEmptyAudioIsSafe()
    {
        SpeechTimeline empty = SpeechTimeline.Build(Array.Empty<float>(), Array.Empty<SpeechSpan>());
        Assert.Empty(empty.Samples);
        Assert.Equal(TimeSpan.Zero, empty.ToOriginal(TimeSpan.Zero));

        var samples = new float[AudioFormat.SampleRate * 4];
        SpeechTimeline timeline = SpeechTimeline.Build(samples, new[]
        {
            new SpeechSpan(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5)),
            new SpeechSpan(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)),
        });
        SpeechSpan merged = Assert.Single(timeline.Spans);
        Assert.Equal(TimeSpan.FromSeconds(1), merged.Start);
        Assert.Equal(TimeSpan.FromSeconds(3), merged.End);
    }
}
