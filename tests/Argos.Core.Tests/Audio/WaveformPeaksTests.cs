using System;
using System.IO;
using Argos.Core.Audio;
using Argos.Core.Tests.Storage;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: picos de la forma de onda y su caché.</summary>
public class WaveformPeaksTests
{
    [Fact]
    public void SilenceInTheMiddleGivesNearZeroPeaks()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "onda.wav");
        WriteToneSilenceTone(wav);

        WaveformPeaks peaks = WaveformPeaks.Compute(wav, CancellationToken.None);

        Assert.InRange(peaks.Min.Length, 180, 220);
        Assert.Equal(peaks.Min.Length, peaks.Max.Length);
        Assert.InRange(peaks.Duration.TotalSeconds, 1.9, 2.1);

        // El silencio va de 0,5 s a 1,5 s: tramos 50 a 149.
        for (int index = 55; index < 145; index++)
        {
            Assert.InRange(Math.Abs(peaks.Min.Span[index]), 0, 3);
            Assert.InRange(Math.Abs(peaks.Max.Span[index]), 0, 3);
        }

        int loud = 0;
        for (int index = 5; index < 45; index++)
        {
            if (Math.Abs(peaks.Max.Span[index]) > 50)
                loud++;
        }
        Assert.True(loud > 10, "El tono debería tener picos altos.");
    }

    [Fact]
    public void BucketReducesTheWaveformToAnyWidth()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, "onda.wav");
        WriteToneSilenceTone(wav);
        WaveformPeaks peaks = WaveformPeaks.Compute(wav, CancellationToken.None);

        (float min, float max) = peaks.Bucket(20, 40);

        Assert.InRange(min, -0.05f, 0.05f);
        Assert.InRange(max, -0.05f, 0.05f);
        Assert.Throws<ArgumentOutOfRangeException>(() => peaks.Bucket(40, 40));
    }

    [Fact]
    public void CacheIsReusedAndExpiresWhenTheAudioChanges()
    {
        using var tmp = new TempDir();
        string audioDir = Path.Combine(tmp.Root, "audio");
        Directory.CreateDirectory(audioDir);
        string wav = Path.Combine(audioDir, "onda.wav");
        WriteToneSilenceTone(wav);

        WaveformPeaks computed = WaveformPeaks.GetOrCompute(audioDir, wav, CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(audioDir, "ondas", "onda.wav.peaks")));

        WaveformPeaks? cached = WaveformPeaks.TryLoadCached(audioDir, wav);
        Assert.NotNull(cached);
        Assert.Equal(computed.Min.ToArray(), cached!.Min.ToArray());
        Assert.Equal(computed.Max.ToArray(), cached.Max.ToArray());
        Assert.Equal(computed.Duration, cached.Duration);

        File.SetLastWriteTimeUtc(wav, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(WaveformPeaks.TryLoadCached(audioDir, wav));

        WaveformPeaks.GetOrCompute(audioDir, wav, CancellationToken.None);
        string peaks = Path.Combine(audioDir, "ondas", "onda.wav.peaks");
        byte[] bytes = File.ReadAllBytes(peaks);
        BitConverter.GetBytes(1).CopyTo(bytes, 4);
        File.WriteAllBytes(peaks, bytes);
        Assert.Null(WaveformPeaks.TryLoadCached(audioDir, wav));
    }

    [Fact]
    public void MissingFileIsReported()
    {
        using var tmp = new TempDir();
        var error = Assert.Throws<FileNotFoundException>(() =>
            WaveformPeaks.Compute(Path.Combine(tmp.Root, "no-existe.mp3"), CancellationToken.None));

        Assert.Contains("No se encuentra el audio", error.Message);
    }

    private static void WriteToneSilenceTone(string path)
    {
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        int total = 44100 * 2;
        byte[] buffer = new byte[total * 2];
        for (int index = 0; index < total; index++)
        {
            double time = index / 44100.0;
            double value = time < 0.5 || time >= 1.5 ? 0.5 * Math.Sin(2 * Math.PI * 440 * time) : 0;
            short sample = (short)(short.MaxValue * value);
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
    }
}
