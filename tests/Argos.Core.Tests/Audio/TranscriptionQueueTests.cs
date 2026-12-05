using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Argos.Transcriber.Protocol;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: cola de transcripción con un proceso falso que habla el protocolo.</summary>
public class TranscriptionQueueTests
{
    [Fact]
    public async Task ThreePendingNotesAreTranscribedSegmentsAndFtsAreWritten()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long first = AddNote(session, photoId, "uno.mp3", 3000, 100);
        long second = AddNote(session, photoId, "dos.mp3", 4000, 200);
        long third = AddNote(session, photoId, "tres.mp3", 5000, 300);
        var settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        queue.ProcessFactory = FakeTranscriber.Success((0, 1000, "hola casa"), (1000, 2000, "del pueblo"));

        var fractions = new List<double>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = 0;
        queue.ProgressChanged += (_, progress) => { lock (fractions) fractions.Add(progress.Fraction); };
        queue.RecordingTranscribed += (_, _) =>
        {
            if (Interlocked.Increment(ref completed) == 3)
                done.TrySetResult();
        };

        queue.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntil(() => !queue.Current.Running && queue.Current.Fraction == 1);

        foreach (long id in new[] { first, second, third })
        {
            Recording recording = Row(session, id)!;
            Assert.Equal(TranscriptState.Done, recording.TranscriptState);
            Assert.Equal("hola casa del pueblo", recording.TranscriptText);
            Assert.Equal(2, session.Db.Catalog.GetTranscriptSegments(id).Count);
        }

        IReadOnlyList<TranscriptHit> hits = TranscriptSearch.Search(session.Db.Catalog, "casa", 10);
        Assert.Equal(3, hits.Count);
        Assert.All(hits, hit => Assert.Contains("[", hit.Snippet));

        lock (fractions)
        {
            Assert.NotEmpty(fractions);
            Assert.True(fractions.SequenceEqual(fractions.OrderBy(value => value)));
            Assert.Equal(1, fractions[^1]);
        }
    }

    [Fact]
    public async Task StopAsyncLeavesTheCurrentNotePendingAndStartResumesIt()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        var settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        var started = new ManualResetEventSlim();
        queue.ProcessFactory = _ => new FakeTranscriberProcess((process, request) =>
        {
            if (request is InfoRequest info)
            {
                process.Send(new InfoResponse(info.Id, "modelo", "CPU"));
                return Task.CompletedTask;
            }

            if (request is TranscribeRequest)
            {
                process.Send(new ProgressResponse(request.Id, 0.05));
                started.Set();
                return Task.Delay(Timeout.Infinite);
            }

            return Task.CompletedTask;
        });

        queue.Start();
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        await queue.StopAsync();

        Assert.Equal(TranscriptState.Pending, Row(session, id)!.TranscriptState);

        queue.ProcessFactory = FakeTranscriber.Success((0, 1500, "vuelve"));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.RecordingTranscribed += (_, _) => done.TrySetResult();
        queue.Start();

        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TranscriptState.Done, Row(session, id)!.TranscriptState);
        Assert.Equal("vuelve", Row(session, id)!.TranscriptText);
    }

    [Fact]
    public async Task AProcessThatDiesTwiceFailsThatNoteAndContinuesWithTheNext()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long broken = AddNote(session, photoId, "uno.mp3", 3000, 200);
        long good = AddNote(session, photoId, "dos.mp3", 3000, 100);
        var settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        var attempts = new ConcurrentDictionary<string, int>();
        queue.ProcessFactory = _ => new FakeTranscriberProcess(async (process, request) =>
        {
            switch (request)
            {
                case InfoRequest info:
                    process.Send(new InfoResponse(info.Id, "modelo", "CPU"));
                    break;
                case TranscribeRequest transcribe when transcribe.Path.EndsWith("uno.mp3", StringComparison.Ordinal):
                    attempts.AddOrUpdate(transcribe.Path, 1, (_, value) => value + 1);
                    process.Send(new ProgressResponse(transcribe.Id, 0.2));
                    await Task.Delay(20).ConfigureAwait(false);
                    process.Exit();
                    break;
                case TranscribeRequest transcribe:
                    process.Send(new TranscribedResponse(transcribe.Id,
                        new[] { new WireTranscriptSegment(0, 1000, "bien") }, false));
                    break;
            }
        });

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.RecordingTranscribed += (_, transcriptId) =>
        {
            if (transcriptId == good)
                done.TrySetResult();
        };

        queue.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntil(() => !queue.Current.Running);

        Recording failed = Row(session, broken)!;
        Assert.Equal(TranscriptState.Failed, failed.TranscriptState);
        Assert.False(string.IsNullOrWhiteSpace(failed.TranscriptError));
        Assert.Equal(TranscriptState.Done, Row(session, good)!.TranscriptState);
        Assert.Equal(2, attempts.Values.Single());
    }

    [Fact]
    public async Task AProcessThatDiesTwiceLaunchesExactlyTwoProcesses()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long broken = AddNote(session, photoId, "uno.mp3", 3000, 100);
        var settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        var launches = 0;
        queue.ProcessFactory = _ =>
        {
            Interlocked.Increment(ref launches);
            return new FakeTranscriberProcess(async (process, request) =>
            {
                if (request is InfoRequest info)
                {
                    process.Send(new InfoResponse(info.Id, "modelo", "CPU"));
                    return;
                }

                if (request is TranscribeRequest transcribe)
                {
                    process.Send(new ProgressResponse(transcribe.Id, 0.2));
                    await Task.Delay(20).ConfigureAwait(false);
                    process.Exit();
                }
            });
        };

        queue.Start();
        await WaitUntil(() => Row(session, broken)!.TranscriptState == TranscriptState.Failed);
        await WaitUntil(() => !queue.Current.Running);

        Assert.Equal(2, launches);
    }

    [Fact]
    public async Task NoProgressFailsAfterTheConfiguredTimeout()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        TranscriberSettings settings = Settings(tmp) with { NoProgressTimeout = TimeSpan.FromMilliseconds(1000) };
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        var launches = 0;
        queue.ProcessFactory = _ =>
        {
            Interlocked.Increment(ref launches);
            return new FakeTranscriberProcess((process, request) =>
            {
                if (request is InfoRequest info)
                    process.Send(new InfoResponse(info.Id, "modelo", "CPU"));
                return Task.CompletedTask;
            });
        };

        queue.Start();
        await WaitUntil(() => Row(session, id)!.TranscriptState == TranscriptState.Failed);
        await WaitUntil(() => !queue.Current.Running);

        Assert.Equal(2, launches);
        Assert.Contains("no responde", Row(session, id)!.TranscriptError);
    }

    [Fact]
    public async Task ProgressResetsTheNoProgressTimeout()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        TranscriberSettings settings = Settings(tmp) with { NoProgressTimeout = TimeSpan.FromMilliseconds(600) };
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        queue.ProcessFactory = _ => new FakeTranscriberProcess(async (process, request) =>
        {
            if (request is InfoRequest info)
            {
                process.Send(new InfoResponse(info.Id, "modelo", "CPU"));
                return;
            }

            if (request is TranscribeRequest transcribe)
            {
                for (var i = 0; i < 5; i++)
                {
                    await Task.Delay(150).ConfigureAwait(false);
                    process.Send(new ProgressResponse(transcribe.Id, (i + 1) / 6.0));
                }

                process.Send(new TranscribedResponse(transcribe.Id,
                    new[] { new WireTranscriptSegment(0, 1000, "sigue") }, false));
            }
        });

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.RecordingTranscribed += (_, _) => done.TrySetResult();
        queue.Start();

        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TranscriptState.Done, Row(session, id)!.TranscriptState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingFileOrZeroDurationFailsWithoutStartingTheProcess(bool missingFile)
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", missingFile ? 3000 : 0, 100, createFile: !missingFile);
        var settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => settings.ResolvedModelPath);
        var launched = 0;
        queue.ProcessFactory = _ =>
        {
            Interlocked.Increment(ref launched);
            return FakeTranscriber.Success((0, 1000, "no"))(settings);
        };

        queue.Start();
        await WaitUntil(() => Row(session, id)!.TranscriptState == TranscriptState.Failed);
        await WaitUntil(() => !queue.Current.Running);

        Assert.Equal(0, launched);
        Assert.Contains("audio", Row(session, id)!.TranscriptError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingModelMarksTheProgressAndLeavesTheNotesPending()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        TranscriberSettings settings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, settings, () => null);
        var launched = 0;
        queue.ProcessFactory = _ =>
        {
            Interlocked.Increment(ref launched);
            return FakeTranscriber.Success((0, 1000, "no"))(settings);
        };

        queue.Start();
        await WaitUntil(() => queue.Current.ModelMissing);
        await WaitUntil(() => !queue.Current.Running);

        Assert.Null(queue.Current.LastError);
        Assert.Equal(TranscriptState.Pending, Row(session, id)!.TranscriptState);
        Assert.Equal(0, launched);
    }

    [Fact]
    public async Task TheProviderCanReturnTheModelAfterStartAndTheQueueRetakesThePendingNotes()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        TranscriberSettings settings = Settings(tmp);
        string? model = null;
        await using var queue = new TranscriptionQueue(session, settings, () => model);
        queue.ProcessFactory = FakeTranscriber.Success((0, 1000, "descargado"));

        queue.Start();
        await WaitUntil(() => queue.Current.ModelMissing);
        await WaitUntil(() => !queue.Current.Running);

        model = settings.ResolvedModelPath;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.RecordingTranscribed += (_, _) => done.TrySetResult();
        queue.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TranscriptState.Done, Row(session, id)!.TranscriptState);
        Assert.Equal("descargado", Row(session, id)!.TranscriptText);
        Assert.False(queue.Current.ModelMissing);
    }

    [Fact]
    public async Task RetryMovesAFailedNoteBackToPending()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 3000, 100);
        session.Db.Catalog.SetTranscriptFailure(id, "falló");
        TranscriberSettings queueSettings = Settings(tmp);
        await using var queue = new TranscriptionQueue(session, queueSettings, () => queueSettings.ResolvedModelPath);

        queue.Retry(id);

        Assert.Equal(TranscriptState.Pending, Row(session, id)!.TranscriptState);
    }

    private static TranscriberSettings Settings(TempDir tmp)
    {
        string executable = Path.Combine(tmp.Root, "argos-transcriber.exe");
        string model = Path.Combine(tmp.Root, "modelo.bin");
        string vad = Path.Combine(tmp.Root, "vad.bin");
        File.WriteAllBytes(executable, []);
        File.WriteAllBytes(model, []);
        File.WriteAllBytes(vad, []);
        return new TranscriberSettings
        {
            ExecutablePath = executable,
            ModelPath = model,
            VadModelPath = vad,
            IdleShutdown = TimeSpan.FromSeconds(1),
        };
    }

    private static Recording? Row(CollectionSession session, long id)
    {
        lock (CatalogGate.Lock)
            return session.Db.Catalog.GetRecording(id);
    }

    private static long InsertPhoto(CollectionSession session, string relPath)
    {
        long folderId = session.Db.Catalog.EnsureFolder("A");
        return session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, relPath));
    }

    private static long AddNote(CollectionSession session, long photoId, string fileName, int durationMs,
        long createdUtc, bool createFile = true)
    {
        if (createFile)
            File.WriteAllBytes(Path.Combine(session.AudioDir, fileName), []);
        return session.Db.Catalog.AddRecording(photoId, fileName, durationMs, createdUtc);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }

        Assert.True(condition(), "La condición no se cumplió a tiempo.");
    }
}
