using System;
using System.IO;
using System.Linq;
using System.Threading;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 120: troceado de una entrevista por fotos y conversión a MP3.</summary>
public class InterviewAudioProcessorTests
{
    private const string Stamp = "20261119214000";

    [Fact]
    public void TenSecondWavWithThreePhotos_ProducesThreeMp3WithDurationsAndNames()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long[] photos = InsertPhotos(session, "A/foto1.jpg", "A/foto2.jpg", "A/foto3.jpg");

        string wav = WriteWav(tmp.Root, Stamp, seconds: 10);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 10000, (0, photos[0], "A/foto1.jpg"), (3000, photos[1], "A/foto2.jpg"),
            (6000, photos[2], "A/foto3.jpg"));

        InterviewProcessingResult result = new InterviewAudioProcessor(session).Process(wav, journal);

        Assert.Equal(3, result.Segments);
        Assert.Equal(3, result.Recordings);
        Assert.Equal(photos, result.PhotoIds);
        Assert.False(File.Exists(wav));
        Assert.False(File.Exists(journal));

        string[] files =
        {
            Path.Combine(session.AudioDir, $"foto1_{Stamp}.mp3"),
            Path.Combine(session.AudioDir, "foto2_20261119214003.mp3"),
            Path.Combine(session.AudioDir, "foto3_20261119214006.mp3"),
        };
        Assert.All(files, path => Assert.True(File.Exists(path), $"Falta {path}"));

        double[] durations = files.Select(DurationSeconds).ToArray();
        Assert.InRange(durations[0], 2.95, 3.05);
        Assert.InRange(durations[1], 2.95, 3.05);
        Assert.InRange(durations[2], 3.95, 4.05);
        Assert.Equal(3, session.Db.Catalog.GetRecordings(photos[0]).Count
            + session.Db.Catalog.GetRecordings(photos[1]).Count
            + session.Db.Catalog.GetRecordings(photos[2]).Count);
    }

    [Fact]
    public void ExistingNames_UseBisAndBis2()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = InsertPhotos(session, "A/foto1.jpg").Single();

        string audioDir = session.AudioDir;
        File.WriteAllBytes(Path.Combine(audioDir, $"foto1_{Stamp}.mp3"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(audioDir, $"foto1_{Stamp}_bis.mp3"), new byte[] { 2 });

        string wav = WriteWav(tmp.Root, Stamp, seconds: 2);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 2000, (0, photo, "A/foto1.jpg"));

        new InterviewAudioProcessor(session).Process(wav, journal);

        Assert.True(File.Exists(Path.Combine(audioDir, $"foto1_{Stamp}_bis2.mp3")));
    }

    [Fact]
    public void ShortSegment_MergesIntoPreviousPhoto()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long[] photos = InsertPhotos(session, "A/a.jpg", "A/b.jpg", "A/c.jpg");

        string wav = WriteWav(tmp.Root, Stamp, seconds: 6);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 6000, (0, photos[0], "A/a.jpg"), (3000, photos[1], "A/b.jpg"),
            (3500, photos[2], "A/c.jpg"));

        InterviewProcessingResult result = new InterviewAudioProcessor(session).Process(wav, journal);

        Assert.Equal(2, result.Segments);
        string a = Path.Combine(session.AudioDir, $"a_{Stamp}.mp3");
        string c = Path.Combine(session.AudioDir, "c_20261119214003.mp3");
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(c));
        Assert.False(File.Exists(Path.Combine(session.AudioDir, "b_20261119214003.mp3")));
        Assert.InRange(DurationSeconds(a), 3.45, 3.55);
        Assert.InRange(DurationSeconds(c), 2.45, 2.55);
    }

    [Fact]
    public void FirstShortSegment_MergesIntoNextPhoto()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long[] photos = InsertPhotos(session, "A/a.jpg", "A/b.jpg", "A/c.jpg");

        string wav = WriteWav(tmp.Root, Stamp, seconds: 5);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 5000, (0, photos[0], "A/a.jpg"), (500, photos[1], "A/b.jpg"),
            (2000, photos[2], "A/c.jpg"));

        new InterviewAudioProcessor(session).Process(wav, journal);

        string b = Path.Combine(session.AudioDir, $"b_{Stamp}.mp3");
        Assert.True(File.Exists(b));
        Assert.False(File.Exists(Path.Combine(session.AudioDir, $"a_{Stamp}.mp3")));
        Assert.InRange(DurationSeconds(b), 1.95, 2.05);
    }

    [Fact]
    public void AudioWithoutPhoto_GoesToSinFotoWithoutRecordingRow()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = InsertPhotos(session, "A/foto1.jpg").Single();

        string wav = WriteWav(tmp.Root, Stamp, seconds: 5);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 5000, (2000, photo, "A/foto1.jpg"));

        InterviewProcessingResult result = new InterviewAudioProcessor(session).Process(wav, journal);

        Assert.Equal(2, result.Segments);
        Assert.Equal(1, result.Recordings);
        string noPhoto = Path.Combine(session.AudioDir, "sin-foto", $"entrevista_{Stamp}.mp3");
        Assert.True(File.Exists(noPhoto));
        Assert.InRange(DurationSeconds(noPhoto), 1.95, 2.05);
        Assert.Single(session.Db.Catalog.GetRecordings(photo));
    }

    [Fact]
    public void BrokenHeaderWithoutStop_IsRepairedAndSplitToTheEnd()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = InsertPhotos(session, "A/foto1.jpg").Single();

        string wav = WriteWav(tmp.Root, Stamp, seconds: 5);
        BreakHeader(wav);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, null, (0, photo, "A/foto1.jpg"));

        InterviewProcessingResult result = new InterviewAudioProcessor(session).Process(wav, journal);

        Assert.Equal(1, result.Segments);
        Assert.InRange(result.DurationMs, 4950, 5050);
        string mp3 = Path.Combine(session.AudioDir, $"foto1_{Stamp}.mp3");
        Assert.True(File.Exists(mp3));
        Assert.InRange(DurationSeconds(mp3), 4.95, 5.05);
        Assert.False(File.Exists(wav));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void EncoderFailure_KeepsWavAndJournal()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = InsertPhotos(session, "A/foto1.jpg").Single();

        string wav = WriteWav(tmp.Root, Stamp, seconds: 2);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 2000, (0, photo, "A/foto1.jpg"));

        var processor = new InterviewAudioProcessor(session, new FailingEncoder());
        InterviewProcessingException error = Assert.Throws<InterviewProcessingException>(
            () => processor.Process(wav, journal));

        Assert.Contains("a salvo", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(wav));
        Assert.True(File.Exists(journal));
        Assert.Empty(session.Db.Catalog.GetRecordings(photo));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*.mp3", SearchOption.AllDirectories));
    }

    [Fact]
    public void RecordingStart_IgnoresBisSuffix()
    {
        using var tmp = new TempDir();
        string wav = Path.Combine(tmp.Root, Stamp + "_bis.wav");
        File.WriteAllBytes(wav, Array.Empty<byte>());

        DateTime start = InterviewRecordingFiles.RecordingStart(wav);

        Assert.Equal(new DateTime(2026, 11, 19, 21, 40, 0, DateTimeKind.Local), start);
    }

    [Fact]
    public void CancelDuringSplit_KeepsWavAndJournalWithoutMp3()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long[] photos = InsertPhotos(session, "A/a.jpg", "A/b.jpg", "A/c.jpg");

        string wav = WriteWav(tmp.Root, Stamp, seconds: 6);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 6000, (0, photos[0], "A/a.jpg"), (2000, photos[1], "A/b.jpg"),
            (4000, photos[2], "A/c.jpg"));

        using var cancellation = new CancellationTokenSource();
        var progress = new CancelOnFirstReport(cancellation);
        Assert.Throws<OperationCanceledException>(
            () => new InterviewAudioProcessor(session).Process(wav, journal, progress, cancellation.Token));

        Assert.True(File.Exists(wav));
        Assert.True(File.Exists(journal));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*.mp3", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public void EmptyEncoderOutput_KeepsWavAndJournal()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = InsertPhotos(session, "A/foto1.jpg").Single();

        string wav = WriteWav(tmp.Root, Stamp, seconds: 2);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        WriteJournal(journal, 2000, (0, photo, "A/foto1.jpg"));

        var processor = new InterviewAudioProcessor(session, new EmptyEncoder());
        InterviewProcessingException error = Assert.Throws<InterviewProcessingException>(
            () => processor.Process(wav, journal));

        Assert.Contains("a salvo", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(wav));
        Assert.True(File.Exists(journal));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*.mp3", SearchOption.AllDirectories));
    }

    private static long[] InsertPhotos(CollectionSession session, params string[] relPaths)
    {
        long folderId = session.Db.Catalog.EnsureFolder("A");
        return relPaths
            .Select(relPath => session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, relPath)))
            .ToArray();
    }

    private static void WriteJournal(string path, long? stop,
        params (long Ms, long PhotoId, string RelPath)[] photos)
    {
        InterviewJournal.WriteStart(path, new WaveFormatInfo(44100, 1, 16),
            new DateTimeOffset(2026, 11, 19, 20, 40, 0, TimeSpan.Zero));
        foreach ((long ms, long photoId, string relPath) in photos)
            InterviewJournal.WritePhoto(path, ms, photoId, relPath);
        if (stop is long value)
            InterviewJournal.WriteStop(path, value);
    }

    private static string WriteWav(string directory, string stamp, double seconds)
    {
        string path = Path.Combine(directory, stamp + ".wav");
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        int samples = (int)(44100 * seconds);
        byte[] buffer = new byte[samples * 2];
        for (int index = 0; index < samples; index++)
        {
            short sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * index / 44100));
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
        return path;
    }

    private static void BreakHeader(string wav)
    {
        using var stream = new FileStream(wav, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        stream.Position = 4;
        stream.Write(new byte[4]);

        byte[] header = new byte[Math.Min(stream.Length, 512)];
        stream.Position = 0;
        stream.ReadExactly(header);
        int data = IndexOf(header, "data"u8);
        Assert.True(data >= 0, "El WAV sintético no tiene bloque de datos.");
        stream.Position = data + 4;
        stream.Write(new byte[4]);
    }

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle)
    {
        for (int index = 0; index <= haystack.Length - needle.Length; index++)
        {
            if (haystack.AsSpan(index, needle.Length).SequenceEqual(needle))
                return index;
        }
        return -1;
    }

    private static double DurationSeconds(string path)
    {
        using var reader = new Mp3FileReader(path);
        return reader.TotalTime.TotalSeconds;
    }

    private sealed class FailingEncoder : IInterviewMp3Encoder
    {
        public void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format,
            string outputPath) => throw new InvalidOperationException("No se pudo cargar el codificador.");
    }

    private sealed class EmptyEncoder : IInterviewMp3Encoder
    {
        public void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format,
            string outputPath) => File.WriteAllBytes(outputPath, Array.Empty<byte>());
    }

    private sealed class CancelOnFirstReport : IProgress<double>
    {
        private readonly CancellationTokenSource _cancellation;

        public CancelOnFirstReport(CancellationTokenSource cancellation) => _cancellation = cancellation;

        public void Report(double value)
        {
            if (!_cancellation.IsCancellationRequested)
                _cancellation.Cancel();
        }
    }
}
