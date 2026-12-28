using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Analysis;

public class AnalysisJobTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FullRunCreatesFacesVectorsCropsAndMarks()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana_1.jpg");
        tmp.WriteJpeg("ana_2.jpg");
        tmp.WriteJpeg("luis_1.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(3, job.Progress.FacesFound);
        Assert.Equal(3, tmp.CountFaces());
        Assert.Equal(3, tmp.CountCrops());
        Assert.Equal(3, tmp.CountImageVectors());
        Assert.Equal(3, tmp.CountAnalysis("faces"));
        Assert.Equal(3, tmp.CountAnalysis("content"));

        var faces = tmp.Session.Db.Catalog.GetFaces(new FaceQuery());
        Assert.All(faces, f => Assert.Equal(FaceState.Unconfirmed, f.State));
        Assert.All(faces, f => Assert.Equal(FaceSource.Detector, f.Source));

        var vectors = tmp.Session.Vectors.GetFaceVectors(FakeEngineHost.FaceModel, faces.Select(f => f.Id).ToArray());
        Assert.Equal(3, vectors.Count);
    }

    [Fact]
    public async Task SecondRunSkipsEverythingWithoutNewFaces()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana_1.jpg");
        tmp.WriteJpeg("ana_2.jpg");
        tmp.WriteJpeg("luis_1.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        await new AnalysisJob(tmp.Session, engine.Client).RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        var second = new AnalysisJob(tmp.Session, engine.Client);
        await second.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        Assert.Equal(JobState.Completed, second.State);
        Assert.Equal(3, second.Progress.Skipped);
        Assert.Equal(0, second.Progress.Done);
        Assert.Equal(0, second.Progress.FacesFound);
        Assert.Equal(3, tmp.CountFaces());
    }

    [Fact]
    public async Task DetectionMatchingExistingFaceAssignsVectorWithoutCreatingFace()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("luis_1.jpg");
        await tmp.ScanAsync();

        Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath("luis_1.jpg")!;
        long faceId = tmp.Session.Db.Catalog.InsertFace(new NewFace(photo.Id, new NormRect(0.1, 0.1, 0.2, 0.2),
            null, FaceState.Confirmed, FaceSource.DigiKam, 0.95));

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(1, tmp.CountFaces());
        Assert.Equal(1, tmp.CountFacesOfPhoto(photo.Id));
        var vectors = tmp.Session.Vectors.GetFaceVectors(FakeEngineHost.FaceModel, new[] { faceId });
        Assert.True(vectors.ContainsKey(faceId));
    }

    [Fact]
    public async Task CancelAndRelaunchKeepsTotalFacesWithoutDuplicates()
    {
        using var tmp = AnalysisTemp.Create();
        const int total = 12;
        tmp.WriteMany("album", total);
        await tmp.ScanAsync();

        await using var holding = new FakeEngineHost(holdAfterFaces: 5);
        var first = new AnalysisJob(tmp.Session, holding.Client, new AnalysisOptions { Parallelism = 1 });
        using var cts = new CancellationTokenSource();
        Task run = first.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, cts.Token);
        Assert.True(await holding.WaitForHeldFace(TimeSpan.FromSeconds(10)), "no llegó la petición retenida");

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(JobState.Cancelled, first.State);
        holding.Release();

        await using var normal = new FakeEngineHost();
        var second = new AnalysisJob(tmp.Session, normal.Client, new AnalysisOptions { Parallelism = 1 });
        await second.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        Assert.Equal(JobState.Completed, second.State);
        Assert.Equal(total, tmp.CountFaces());

        long[] photos = tmp.Session.Db.Catalog.GetPhotos().Select(p => p.Id).ToArray();
        foreach (long photoId in photos)
            Assert.Equal(1, tmp.CountFacesOfPhoto(photoId));
    }

    [Fact]
    public async Task CancelWhilePausedStillAllowsRelaunch()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 8);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(holdAll: true);
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 1 });
        using var cts = new CancellationTokenSource();
        Task run = job.RunAsync(null, AnalysisTasks.Faces, cts.Token);
        Assert.True(await engine.WaitForFirstFace(TimeSpan.FromSeconds(10)), "no llegó ninguna cara");

        job.Pause();
        Assert.Equal(JobState.Paused, job.State);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(JobState.Cancelled, job.State);
        engine.Release();

        await using var normal = new FakeEngineHost();
        var second = new AnalysisJob(tmp.Session, normal.Client);
        await second.RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(JobState.Completed, second.State);
        Assert.Equal(8, tmp.CountFaces());
    }

    [Fact]
    public async Task FolderScopeOnlyCoversThatFolderTree()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("A/ana_1.jpg");
        tmp.WriteJpeg("A/sub/ana_2.jpg");
        tmp.WriteJpeg("B/luis_1.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunAsync("A", AnalysisTasks.Faces, TestToken);

        Assert.Equal(2, job.Progress.Total);
        Assert.Equal(2, tmp.CountFaces());
        Assert.Equal(2, tmp.CountAnalysis("faces"));
        Assert.False(IsAnalyzed(tmp, "B/luis_1.jpg", "faces"));
    }

    [Fact]
    public async Task PhotoIdScopeAnalyzesOnlyThosePhotos()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana_1.jpg");
        tmp.WriteJpeg("ana_2.jpg");
        tmp.WriteJpeg("luis_1.jpg");
        await tmp.ScanAsync();

        Photo first = tmp.Session.Db.Catalog.GetPhotoByPath("ana_1.jpg")!;
        Photo second = tmp.Session.Db.Catalog.GetPhotoByPath("ana_2.jpg")!;
        Photo outside = tmp.Session.Db.Catalog.GetPhotoByPath("luis_1.jpg")!;

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunPhotosAsync(new[] { first.Id, second.Id }, AnalysisTasks.Faces, TestToken);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, job.Progress.Total);
        Assert.Equal(2, tmp.CountFaces());
        Assert.Equal(1, tmp.CountFacesOfPhoto(first.Id));
        Assert.Equal(1, tmp.CountFacesOfPhoto(second.Id));
        Assert.Equal(0, tmp.CountFacesOfPhoto(outside.Id));
        Assert.True(tmp.Session.Db.Catalog.IsAnalyzed(first.Id, "faces", FakeEngineHost.FaceModel, first.ContentHash));
        Assert.False(tmp.Session.Db.Catalog.IsAnalyzed(outside.Id, "faces", FakeEngineHost.FaceModel, outside.ContentHash));
    }

    [Fact]
    public async Task CorruptFileFailsThatPhotoOnlyAndRecordsReason()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("buena_1.jpg");
        tmp.WriteJpeg("corrupta.jpg");
        tmp.WriteJpeg("buena_2.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(
            path => path.Contains("corrupta", StringComparison.OrdinalIgnoreCase));
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(1, job.Progress.Failed);
        Assert.Equal(2, tmp.CountFaces());
        Assert.Equal(2, tmp.CountAnalysis("faces"));
        Assert.NotNull(job.LastError);
        Assert.Contains("corrupta", job.LastError!);
        Assert.Contains("no se pudo leer", job.LastError!);
    }

    [Fact]
    public async Task PauseStopsSendingRequestsAndResumeFinishes()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 40);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(delayMs: 10);
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 1 });
        Task run = job.RunAsync(null, AnalysisTasks.Faces, TestToken);
        Assert.True(await engine.WaitForFirstFace(TimeSpan.FromSeconds(10)), "no llegó ninguna cara");

        job.Pause();
        Assert.Equal(JobState.Paused, job.State);
        await Task.Delay(100, TestToken);

        int requests = engine.FaceRequests;
        await Task.Delay(500, TestToken);
        Assert.Equal(JobState.Paused, job.State);
        Assert.Equal(requests, engine.FaceRequests);
        Assert.True(engine.FaceRequests < 40, "el análisis terminó antes de poder pausar");

        job.Resume();
        await run;
        Assert.Equal(JobState.Completed, job.State);
    }

    [Fact]
    public async Task PhotosAnalyzedFiresInBatchesOfAtMost50()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 120);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 4 });
        var collector = new BatchCollector();
        job.PhotosAnalyzed += collector.OnAnalyzed;

        await job.RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(120, collector.Ids.Distinct().Count());
        Assert.Equal(3, collector.Batches.Count);
        Assert.All(collector.Batches, size => Assert.InRange(size, 1, 50));
        Assert.Equal(120, job.Progress.FacesFound);
    }

    [Fact]
    public async Task ProgressIsThrottledToFourPerSecond()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 40);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(delayMs: 25);
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 1 });
        var collector = new ProgressCollector();
        job.ProgressChanged += collector.OnProgress;

        var watch = Stopwatch.StartNew();
        await job.RunAsync(null, AnalysisTasks.Faces, TestToken);
        watch.Stop();

        double allowed = watch.Elapsed.TotalSeconds * 4 + 3;
        Assert.True(collector.Count <= allowed,
            $"se emitieron {collector.Count} eventos en {watch.Elapsed.TotalSeconds:0.00} s");
        Assert.True(collector.Count >= 2, "faltó el evento final de estado");
    }

    [Fact]
    public async Task LowDetectionScoreIsDiscarded()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(detScore: 0.3);
        await new AnalysisJob(tmp.Session, engine.Client).RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(0, tmp.CountFaces());
    }

    [Fact]
    public async Task BlurryDetectionIsDiscarded()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(blurryCrop: true);
        await new AnalysisJob(tmp.Session, engine.Client).RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(0, tmp.CountFaces());
    }

    [Fact]
    public async Task MinFacePxIsForwardedToEngine()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { MinFacePx = 80 });

        await job.RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(80, engine.LastMinFacePx);
    }

    [Fact]
    public async Task ReprocessIgnoresPreviousAnalysisWithoutDuplicatingFaces()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana_1.jpg");
        tmp.WriteJpeg("ana_2.jpg");
        tmp.WriteJpeg("luis_1.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        await new AnalysisJob(tmp.Session, engine.Client).RunAsync(null, AnalysisTasks.Faces, TestToken);

        var second = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Reprocess = true });
        await second.RunAsync(null, AnalysisTasks.Faces, TestToken);

        Assert.Equal(0, second.Progress.Skipped);
        Assert.Equal(3, second.Progress.Done);
        Assert.Equal(3, tmp.CountFaces());
    }

    [Fact]
    public async Task MissingContentModelSkipsContentAndReportsIt()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana.jpg");
        tmp.WriteJpeg("luis.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(contentModel: null);
        var job = new AnalysisJob(tmp.Session, engine.Client);

        await job.RunAsync(null, AnalysisTasks.Faces | AnalysisTasks.Content, TestToken);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, tmp.CountAnalysis("faces"));
        Assert.Equal(0, tmp.CountAnalysis("content"));
        Assert.NotNull(job.Progress.Current);
        Assert.Contains("contenido", job.Progress.Current!);
    }

    [Fact]
    public async Task RunAsyncOnTheSameJobWhileRunningThrows()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 4);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(holdAll: true);
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 1 });
        Task run = job.RunAsync(null, AnalysisTasks.Faces, TestToken);
        Assert.True(await engine.WaitForFirstFace(TimeSpan.FromSeconds(10)));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => job.RunAsync(null, AnalysisTasks.Faces, TestToken));

        engine.Release();
        await run;
    }

    [Fact]
    public async Task RequestStop_CancelsRunAndWaitForStopReturnsWhenStopped()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteMany("album", 40);
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost(delayMs: 25);
        var job = new AnalysisJob(tmp.Session, engine.Client, new AnalysisOptions { Parallelism = 1 });
        Task run = job.RunAsync(null, AnalysisTasks.Faces, TestToken);
        Assert.True(await engine.WaitForFirstFace(TimeSpan.FromSeconds(10)), "no llegó ninguna cara");

        job.RequestStop();

        Assert.True(job.WaitForStop(TimeSpan.FromSeconds(20)), "el trabajo no se detuvo a tiempo");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task RequestStop_BeforeRunAsync_IsRememberedAndRunIsCancelled()
    {
        using var tmp = AnalysisTemp.Create();
        tmp.WriteJpeg("ana_1.jpg");
        await tmp.ScanAsync();

        await using var engine = new FakeEngineHost();
        var job = new AnalysisJob(tmp.Session, engine.Client);

        job.RequestStop();
        Assert.True(job.WaitForStop(TimeSpan.FromMilliseconds(50)), "sin ejecución no hay nada que esperar");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunAsync(null, AnalysisTasks.Faces, TestToken));
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal(0, tmp.CountFaces());
    }

    [Fact]
    public void ConstructorRejectsNullArguments()
    {
        using var tmp = AnalysisTemp.Create();
        var client = UnusedClient();

        Assert.Throws<ArgumentNullException>(() => new AnalysisJob(null!, client));
        Assert.Throws<ArgumentNullException>(() => new AnalysisJob(tmp.Session, null!));
    }

    [Fact]
    public void ConstructorRejectsInvalidParallelism()
    {
        using var tmp = AnalysisTemp.Create();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new AnalysisJob(tmp.Session, UnusedClient(), new AnalysisOptions { Parallelism = 0 }));
    }

    [Fact]
    public async Task ReadOnlySessionIsRejected()
    {
        string root = Path.Combine(Path.GetTempPath(), "argos-analysis-ro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using (CollectionSession.Open(root))
            {
                // Crea `_argos\argos.db` para poder abrirla después en solo lectura.
            }

            using var readOnly = CollectionSession.Open(root, new CollectionOpenOptions(ForceReadOnly: true));
            await using var engine = new FakeEngineHost();
            var job = new AnalysisJob(readOnly, engine.Client);

            await Assert.ThrowsAsync<ReadOnlyCatalogException>(
                () => job.RunAsync(null, AnalysisTasks.Faces, TestToken));
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Un fichero aún bloqueado no debe hacer fallar la prueba.
            }
        }
    }

    private static EngineClient UnusedClient() =>
        new(new EngineOptions("fake-engine", string.Empty), _ => throw new InvalidOperationException("no debe arrancar"));

    private static bool IsAnalyzed(AnalysisTemp tmp, string relPath, string task)
    {
        Photo? photo = tmp.Session.Db.Catalog.GetPhotoByPath(relPath);
        return photo is not null && tmp.Session.Db.Catalog.IsAnalyzed(photo.Id, task, FakeEngineHost.FaceModel, photo.ContentHash);
    }
}
