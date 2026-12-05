using System;
using System.IO;
using System.Linq;
using Argos.Core.Audio;
using Argos.Core.Tests.Storage;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: lectura y escritura de tramas MP3 sin recodificar.</summary>
public class Mp3FramesTests
{
    [Fact]
    public void ReadsTheAudioFramesAndTheirDuration()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "nota.mp3");
        WriteTone(path, seconds: 2);

        Mp3FileInfo info = Mp3Frames.Read(path);

        Assert.Equal(44100, info.SampleRate);
        Assert.Equal(1, info.Channels);
        Assert.True(info.Frames.Count > 10);
        Assert.InRange(info.DurationMs, 1850, 2150);
    }

    [Fact]
    public void WritesARangeOfFramesWithTheExpectedDuration()
    {
        using var tmp = new TempDir();
        string source = Path.Combine(tmp.Root, "nota.mp3");
        string half = Path.Combine(tmp.Root, "mitad.mp3");
        WriteTone(source, seconds: 2);
        Mp3FileInfo info = Mp3Frames.Read(source);
        int boundary = info.Frames.Count / 2;

        Mp3Frames.WriteFrameRange(source, info, 0, boundary, half);

        Mp3FileInfo result = Mp3Frames.Read(half);
        Assert.Equal(boundary, result.Frames.Count);
        Assert.InRange(result.DurationMs, 900, 1100);
    }

    [Fact]
    public void ConcatenatesTheFrameBytesOfBothFiles()
    {
        using var tmp = new TempDir();
        string first = Path.Combine(tmp.Root, "a.mp3");
        string second = Path.Combine(tmp.Root, "b.mp3");
        string joined = Path.Combine(tmp.Root, "unido.mp3");
        WriteTone(first, seconds: 1);
        WriteTone(second, seconds: 1);
        Mp3FileInfo firstInfo = Mp3Frames.Read(first);
        Mp3FileInfo secondInfo = Mp3Frames.Read(second);

        Mp3Frames.Concatenate(joined, (first, firstInfo), (second, secondInfo));

        Mp3FileInfo result = Mp3Frames.Read(joined);
        Assert.Equal(firstInfo.Frames.Count + secondInfo.Frames.Count, result.Frames.Count);
        Assert.Equal(FrameBytes(first).Concat(FrameBytes(second)).ToArray(), FrameBytes(joined));
        Assert.InRange(result.DurationMs, 1850, 2150);
    }

    [Fact]
    public void AFileWithoutMpegFramesIsRejected()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "roto.mp3");
        File.WriteAllBytes(path, new byte[100]);

        Assert.Throws<InvalidDataException>(() => Mp3Frames.Read(path));
    }

    private static byte[] FrameBytes(string path)
    {
        Mp3FileInfo info = Mp3Frames.Read(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new MemoryStream();
        foreach (Mp3FrameRange frame in info.Frames)
        {
            stream.Position = frame.Offset;
            byte[] buffer = new byte[frame.Length];
            stream.ReadExactly(buffer);
            output.Write(buffer);
        }
        return output.ToArray();
    }

    private static void WriteTone(string path, double seconds)
    {
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new LameMP3FileWriter(path, format, 320);
        int samples = (int)(44100 * seconds);
        byte[] buffer = new byte[samples * 2];
        for (int index = 0; index < samples; index++)
        {
            short sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * index / 44100));
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
    }
}
