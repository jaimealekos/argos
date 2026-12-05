using System.Threading.Tasks;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.Tests.Memory;

/// <summary>Fuente de audio falsa: entrega un tono sintético sin micrófono.</summary>
internal sealed class FakeAudioSource : IAudioSource
{
    private const int SampleRate = 44100;
    private const int Channels = 1;
    private const int BitsPerSample = 16;

    private readonly int _sampleCount;

    public FakeAudioSource(double seconds = 1.0)
    {
        Format = new WaveFormatInfo(SampleRate, Channels, BitsPerSample);
        _sampleCount = (int)(SampleRate * seconds) * Channels;
    }

    public WaveFormatInfo Format { get; }

    public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

    public void Start() => DataAvailable?.Invoke(this, SyntheticPcm());

    public void Stop()
    {
    }

    public void Dispose()
    {
    }

    private byte[] SyntheticPcm()
    {
        var bytes = new byte[_sampleCount * 2];
        const double amplitude = 0.5 * short.MaxValue;
        for (int i = 0; i < _sampleCount; i++)
        {
            short sample = (short)(amplitude * Math.Sin(2 * Math.PI * 440 * i / SampleRate));
            bytes[i * 2] = (byte)(sample & 0xFF);
            bytes[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return bytes;
    }
}

/// <summary>Apoyo común de las pruebas del módulo de memoria.</summary>
internal static class MemoryTestSupport
{
    /// <summary>Espera activa a que se cumpla una condición, con tiempo máximo.</summary>
    public static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(50);
        }

        Assert.True(condition(), $"No se cumplió la condición en {timeoutMs} ms.");
    }
}
