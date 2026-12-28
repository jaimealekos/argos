using System;
using System.IO;
using System.Text;
using Argos.Core.Audio;
using Argos.Core.Tests.Storage;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

public class VoiceRecorderTests
{
    [Fact]
    public void RecordingOneSecondProducesRiffWav()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        using var recorder = new VoiceRecorder(new FakeAudioSource(seconds: 1.0));

        recorder.Start(wav);
        Assert.True(recorder.IsRecording);

        TimeSpan duration = recorder.Stop();

        Assert.False(recorder.IsRecording);
        Assert.InRange(duration.TotalSeconds, 0.9, 1.1);
        Assert.True(File.Exists(wav));
        Assert.Equal("RIFF", Encoding.ASCII.GetString(File.ReadAllBytes(wav), 0, 4));
    }

    [Fact]
    public void LevelIsPositiveDuringSineRecording()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        using var recorder = new VoiceRecorder(new FakeAudioSource(seconds: 1.0));

        recorder.Start(wav);
        Assert.True(recorder.Level > 0f);
        Assert.InRange(recorder.Level, 0f, 1f);

        recorder.Stop();
    }

    [Fact]
    public void StopWithoutStartThrows()
    {
        using var recorder = new VoiceRecorder(new FakeAudioSource());

        var ex = Assert.Throws<InvalidOperationException>(() => recorder.Stop());
        Assert.Equal("No hay ninguna grabación en curso.", ex.Message);
    }

    [Fact]
    public void StartWhenSourceThrowsCleansUpAndRethrows()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        using var recorder = new VoiceRecorder(new FailingAudioSource());

        Assert.Throws<InvalidOperationException>(() => recorder.Start(wav));

        Assert.False(recorder.IsRecording);
        Assert.Throws<InvalidOperationException>(() => recorder.Stop());
    }

    [Fact]
    public void DisposeWhileRecordingStopsSourceAndClosesWav()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        var source = new FakeAudioSource(seconds: 1.0);
        var recorder = new VoiceRecorder(source);

        recorder.Start(wav);
        recorder.Dispose();

        Assert.True(source.Stopped);
        Assert.False(recorder.IsRecording);
        using var reader = new WaveFileReader(wav);
        Assert.True(reader.TotalTime.TotalSeconds > 0.9);
    }

    [Fact]
    public void LiveWaveformGetsTheCapturedAudio()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        using var recorder = new VoiceRecorder(new FakeAudioSource(seconds: 0.2));

        recorder.Start(wav);

        Assert.NotNull(recorder.Live);
        Assert.Equal(200, recorder.Live!.DurationMs);

        recorder.Stop();
    }

    [Fact]
    public void LiveWaveformIsNullWhenSourceIsNotSixteenBits()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "nota.wav");
        using var recorder = new VoiceRecorder(new EightBitAudioSource());

        recorder.Start(wav);

        Assert.Null(recorder.Live);

        recorder.Stop();
    }

    private sealed class EightBitAudioSource : IAudioSource
    {
        public WaveFormatInfo Format { get; } = new(8000, 1, 8);

        public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable
        {
            add { }
            remove { }
        }

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }
}
