using System;
using Argos.Core.Audio;

namespace Argos.Core.Tests.Audio;

/// <summary>Fuente de audio falsa: entrega un tono seno sintético sin micrófono.</summary>
internal sealed class FakeAudioSource : IAudioSource
{
    private const int SampleRate = 44100;
    private const int Channels = 1;
    private const int BitsPerSample = 16;

    private readonly int _sampleCount;
    private readonly double _frequency;

    public FakeAudioSource(double seconds = 1.0, double frequency = 440)
    {
        Format = new WaveFormatInfo(SampleRate, Channels, BitsPerSample);
        _sampleCount = (int)(SampleRate * seconds) * Channels;
        _frequency = frequency;
    }

    public WaveFormatInfo Format { get; }

    public bool Started { get; private set; }

    public bool Stopped { get; private set; }

    public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

    public void Start()
    {
        Started = true;
        DataAvailable?.Invoke(this, SyntheticPcm());
    }

    public void Stop() => Stopped = true;

    public void Dispose()
    {
    }

    /// <summary>PCM little-endian del tono, con toda la señal de golpe.</summary>
    public byte[] SyntheticPcm()
    {
        var bytes = new byte[_sampleCount * 2];
        const double amplitude = 0.5 * short.MaxValue;
        for (int i = 0; i < _sampleCount; i++)
        {
            short sample = (short)(amplitude * Math.Sin(2 * Math.PI * _frequency * i / SampleRate));
            bytes[i * 2] = (byte)(sample & 0xFF);
            bytes[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return bytes;
    }
}

/// <summary>Fuente que falla al arrancar, para probar la limpieza del grabador.</summary>
internal sealed class FailingAudioSource : IAudioSource
{
    public WaveFormatInfo Format { get; } = new(44100, 1, 16);

    public bool Stopped { get; private set; }

    public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable
    {
        add { }
        remove { }
    }

    public void Start() => throw new InvalidOperationException("El dispositivo de captura falló.");

    public void Stop() => Stopped = true;

    public void Dispose()
    {
    }
}
