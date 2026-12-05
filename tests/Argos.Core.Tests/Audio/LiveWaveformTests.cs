using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Audio;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 163: picos en vivo y pirámide de la onda de la entrevista.</summary>
public class LiveWaveformTests
{
    [Fact]
    public void OneSecondOfSilence_LastsOneSecondAndHasNoPeak()
    {
        var waveform = new LiveWaveform(44100, 1);

        waveform.AppendPcm16(Silence(44100, 1000));

        Assert.Equal(1000, waveform.DurationMs);
        Assert.Equal(0f, waveform.PeakAt(0, 1000));
    }

    [Fact]
    public void ToneBetween500And600Milliseconds_ShowsHalfPeakOnlyThere()
    {
        const int sampleRate = 44100;
        byte[] pcm = Silence(sampleRate, 1000);
        for (int frame = sampleRate / 2; frame < sampleRate * 6 / 10; frame++)
            WriteSample(pcm, frame, 16384);

        var waveform = new LiveWaveform(sampleRate, 1);
        waveform.AppendPcm16(pcm);

        Assert.InRange(waveform.PeakAt(500, 600), 0.49f, 0.51f);
        Assert.Equal(0f, waveform.PeakAt(0, 490));
    }

    [Fact]
    public void StereoWithOneChannelAtMaximum_Clips()
    {
        const int sampleRate = 44100;
        int frames = sampleRate / 10;
        var pcm = new byte[frames * 4];
        for (int frame = 0; frame < frames; frame++)
        {
            WriteChannelSample(pcm, frame, 2, 0, 0);
            WriteChannelSample(pcm, frame, 2, 1, 32767);
        }

        var waveform = new LiveWaveform(sampleRate, 2);
        waveform.AppendPcm16(pcm);

        Assert.InRange(waveform.PeakAt(0, 100), 0.99f, 1f);
        Assert.True(waveform.HasClipping(0, 100));
    }

    [Fact]
    public void Minus32768_CountsAsFullPeak()
    {
        const int sampleRate = 44100;
        byte[] pcm = Silence(sampleRate, 100);
        for (int frame = 0; frame < sampleRate / 10; frame++)
            WriteSample(pcm, frame, short.MinValue);

        var waveform = new LiveWaveform(sampleRate, 1);
        waveform.AppendPcm16(pcm);

        Assert.Equal(1f, waveform.PeakAt(0, 100));
        Assert.True(waveform.HasClipping(0, 100));
    }

    [Fact]
    public void OddBlocksAndSplitFrames_GiveTheSameAsOneBlock()
    {
        const int sampleRate = 44100;
        const int channels = 2;
        int frames = sampleRate * 200 / 1000;
        var pcm = new byte[frames * channels * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            WriteChannelSample(pcm, frame, channels, 0, (short)((frame * 37) % 20000));
            WriteChannelSample(pcm, frame, channels, 1, (short)(-(frame * 53) % 30000));
        }

        var single = new LiveWaveform(sampleRate, channels);
        single.AppendPcm16(pcm);

        var split = new LiveWaveform(sampleRate, channels);
        int[] chunkSizes = { 1, 3, 7, 13, 29, 61, 127, 251 };
        int offset = 0;
        int chunk = 0;
        while (offset < pcm.Length)
        {
            int size = Math.Min(chunkSizes[chunk % chunkSizes.Length], pcm.Length - offset);
            split.AppendPcm16(new ReadOnlySpan<byte>(pcm, offset, size));
            offset += size;
            chunk++;
        }

        Assert.Equal(single.DurationMs, split.DurationMs);
        var expected = new float[100];
        var actual = new float[100];
        single.Fill(0, 200, expected);
        split.Fill(0, 200, actual);
        Assert.Equal(expected, actual);

        var byteByByte = new LiveWaveform(sampleRate, channels);
        for (int index = 0; index < pcm.Length; index++)
            byteByByte.AppendPcm16(new ReadOnlySpan<byte>(pcm, index, 1));

        Assert.Equal(single.DurationMs, byteByByte.DurationMs);
        byteByByte.Fill(0, 200, actual);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FillOnOneHourWithThousandColumns_MatchesNaiveAndIsFast()
    {
        const int sampleRate = 1000;
        const int totalMs = 3_600_000;
        const int columns = 1000;
        int samplesPerBucket = sampleRate * LiveWaveform.BucketMilliseconds / 1000;
        int frames = (int)((long)sampleRate * totalMs / 1000);
        var pcm = new byte[frames * 2];
        var expectedBuckets = new float[frames / samplesPerBucket];

        for (int frame = 0; frame < frames; frame++)
        {
            short sample = (short)(frame % 60000 - 30000);
            WriteSample(pcm, frame, sample);
            int bucket = frame / samplesPerBucket;
            float peak = Math.Abs((int)sample) / 32768f;
            if (peak > expectedBuckets[bucket])
                expectedBuckets[bucket] = peak;
        }

        var waveform = new LiveWaveform(sampleRate, 1);
        const int chunkSize = 4093;
        for (int offset = 0; offset < pcm.Length; offset += chunkSize)
        {
            int size = Math.Min(chunkSize, pcm.Length - offset);
            waveform.AppendPcm16(new ReadOnlySpan<byte>(pcm, offset, size));
        }

        var warm = new float[columns];
        waveform.Fill(0, totalMs, warm);

        var actual = new float[columns];
        var stopwatch = Stopwatch.StartNew();
        waveform.Fill(0, totalMs, actual);
        stopwatch.Stop();

        for (int column = 0; column < columns; column += 53)
        {
            long start = (long)column * totalMs / columns;
            long end = (long)(column + 1) * totalMs / columns;
            int first = (int)(start / LiveWaveform.BucketMilliseconds);
            int last = (int)((end + LiveWaveform.BucketMilliseconds - 1) / LiveWaveform.BucketMilliseconds);

            float naive = 0f;
            for (int bucket = first; bucket < last; bucket++)
                naive = Math.Max(naive, expectedBuckets[bucket]);

            Assert.Equal(naive, actual[column], 6);
        }

        Assert.True(stopwatch.ElapsedMilliseconds < 50, $"Fill tardó {stopwatch.ElapsedMilliseconds} ms.");
        Assert.True(waveform.LastBucketReads < 100_000, $"Fill leyó {waveform.LastBucketReads} casillas; debe usar la pirámide.");
    }

    [Fact]
    public void FillOnOneHourWithNineHundredNinetySevenColumns_MatchesNaiveInEveryColumn()
    {
        const int sampleRate = 1000;
        const int totalMs = 3_600_000;
        const int columns = 997;
        (byte[] pcm, float[] expectedBuckets) = BuildOneHourPcm(sampleRate, totalMs);

        var waveform = new LiveWaveform(sampleRate, 1);
        const int chunkSize = 4093;
        for (int offset = 0; offset < pcm.Length; offset += chunkSize)
        {
            int size = Math.Min(chunkSize, pcm.Length - offset);
            waveform.AppendPcm16(new ReadOnlySpan<byte>(pcm, offset, size));
        }

        var actual = new float[columns];
        waveform.Fill(0, totalMs, actual);

        for (int column = 0; column < columns; column++)
        {
            long start = (long)column * totalMs / columns;
            long end = (long)(column + 1) * totalMs / columns;
            int first = (int)(start / LiveWaveform.BucketMilliseconds);
            int last = (int)((end + LiveWaveform.BucketMilliseconds - 1) / LiveWaveform.BucketMilliseconds);

            float naive = 0f;
            for (int bucket = first; bucket < last; bucket++)
                naive = Math.Max(naive, expectedBuckets[bucket]);

            Assert.Equal(naive, actual[column], 6);
        }
    }

    [Fact]
    public void FillWithMoreColumnsThanMilliseconds_UsesTheContainingTenMillisecondBucket()
    {
        const int sampleRate = 1000;
        byte[] pcm = Silence(sampleRate, 100);
        for (int frame = 50; frame < 60; frame++)
            WriteSample(pcm, frame, 16000);

        var waveform = new LiveWaveform(sampleRate, 1);
        waveform.AppendPcm16(pcm);

        var peaks = new float[20];
        waveform.Fill(50, 60, peaks);

        float expected = 16000 / 32768f;
        Assert.All(peaks, peak => Assert.Equal(expected, peak, 6));
    }

    [Fact]
    public void FillOutsideTheRecordedRange_LeavesZeros()
    {
        var waveform = new LiveWaveform(44100, 1);
        waveform.AppendPcm16(Silence(44100, 100));

        var peaks = new float[10];
        Array.Fill(peaks, 1f);
        waveform.Fill(1000, 2000, peaks);
        Assert.All(peaks, peak => Assert.Equal(0f, peak));

        Array.Fill(peaks, 1f);
        waveform.Fill(-500, -100, peaks);
        Assert.All(peaks, peak => Assert.Equal(0f, peak));
    }

    [Fact]
    public void FillWithReversedOrEmptyRange_DoesNotThrow()
    {
        var waveform = new LiveWaveform(44100, 1);
        waveform.AppendPcm16(Silence(44100, 100));

        var peaks = new float[5];
        waveform.Fill(500, 500, peaks);
        Assert.All(peaks, peak => Assert.Equal(0f, peak));

        waveform.Fill(600, 500, peaks);
        Assert.All(peaks, peak => Assert.Equal(0f, peak));

        waveform.Fill(0, 100, Span<float>.Empty);
    }

    [Fact]
    public void IncompleteBucket_IsNotCountedInDuration()
    {
        var waveform = new LiveWaveform(44100, 1);

        waveform.AppendPcm16(Silence(44100, 5));

        Assert.Equal(0, waveform.DurationMs);
    }

    [Fact]
    public void OneWriterAndOneReader_DoNotThrow()
    {
        var waveform = new LiveWaveform(44100, 1);
        var block = new byte[882];
        for (int frame = 0; frame < 441; frame++)
            WriteSample(block, frame, (short)(frame % 20000));

        var errors = new ConcurrentQueue<Exception>();
        using var cancellation = new CancellationTokenSource();

        Task writer = Task.Run(() =>
        {
            try
            {
                var random = new Random(7);
                while (!cancellation.IsCancellationRequested)
                {
                    int size = random.Next(1, block.Length + 1);
                    waveform.AppendPcm16(new ReadOnlySpan<byte>(block, 0, size));
                    Thread.Sleep(1);
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        });

        Task reader = Task.Run(() =>
        {
            try
            {
                var peaks = new float[200];
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < 1000)
                {
                    waveform.Fill(0, Math.Max(1, waveform.DurationMs), peaks);
                    waveform.PeakAt(0, waveform.DurationMs);
                }
            }
            catch (Exception ex)
            {
                errors.Enqueue(ex);
            }
        });

        Thread.Sleep(1000);
        cancellation.Cancel();
        Task.WaitAll(writer, reader);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(44100, 0)]
    [InlineData(44100, -2)]
    public void Constructor_RejectsNonPositiveValues(int sampleRate, int channels)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiveWaveform(sampleRate, channels));
    }

    private static byte[] Silence(int sampleRate, int milliseconds)
    {
        int frames = sampleRate * milliseconds / 1000;
        return new byte[frames * 2];
    }

    private static (byte[] Pcm, float[] Buckets) BuildOneHourPcm(int sampleRate, int totalMs)
    {
        int samplesPerBucket = sampleRate * LiveWaveform.BucketMilliseconds / 1000;
        int frames = (int)((long)sampleRate * totalMs / 1000);
        var pcm = new byte[frames * 2];
        var buckets = new float[frames / samplesPerBucket];

        for (int frame = 0; frame < frames; frame++)
        {
            short sample = (short)(frame % 60000 - 30000);
            WriteSample(pcm, frame, sample);
            int bucket = frame / samplesPerBucket;
            float peak = Math.Abs((int)sample) / 32768f;
            if (peak > buckets[bucket])
                buckets[bucket] = peak;
        }

        return (pcm, buckets);
    }

    private static void WriteSample(byte[] pcm, int frame, short value)
    {
        pcm[frame * 2] = (byte)(value & 0xFF);
        pcm[frame * 2 + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteChannelSample(byte[] pcm, int frame, int channels, int channel, short value)
    {
        int offset = (frame * channels + channel) * 2;
        pcm[offset] = (byte)(value & 0xFF);
        pcm[offset + 1] = (byte)((value >> 8) & 0xFF);
    }
}
