using System.IO;
using Argos.App.Browser;
using Argos.App.Common;
using Xunit;

namespace Argos.App.Tests.Browser;

public class LandingRecorderTests
{
    private const string CollectionPath = @"C:\Fotos\Familia";

    [Fact]
    public void Schedule_WritesOnlyAfterTheDelay()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        using var recorder = new LandingRecorder(cache, CollectionPath, TimeSpan.FromMilliseconds(100));

        recorder.Schedule(new LandingSnapshot(new long[] { 1, 2 }, 2));
        Assert.Null(cache.ReadLanding(CollectionPath));

        Assert.True(WaitUntil(() => cache.ReadLanding(CollectionPath) is not null), "no se escribió la pantalla de llegada");
        Assert.Equal(new long[] { 1, 2 }, cache.ReadLanding(CollectionPath)!.GridPhotoIds);
    }

    [Fact]
    public void Schedule_RestartsTheDelayAndKeepsTheLastSnapshot()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        using var recorder = new LandingRecorder(cache, CollectionPath, TimeSpan.FromMilliseconds(300));

        recorder.Schedule(new LandingSnapshot(new long[] { 1 }, 1));
        recorder.Schedule(new LandingSnapshot(new long[] { 1, 2, 3 }, 3));

        Assert.True(WaitUntil(() => cache.ReadLanding(CollectionPath) is not null), "no se escribió la pantalla de llegada");
        Assert.Equal(3, cache.ReadLanding(CollectionPath)!.PreviewPhotoId);
    }

    [Fact]
    public void Schedule_WithEmptyGrid_WritesNothing()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        using var recorder = new LandingRecorder(cache, CollectionPath, TimeSpan.FromMilliseconds(50));

        recorder.Schedule(new LandingSnapshot(Array.Empty<long>(), null));
        recorder.Flush();

        Assert.Null(cache.ReadLanding(CollectionPath));
    }

    [Fact]
    public void Dispose_WritesPendingSnapshotOffTheCallingThread()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        var recorder = new LandingRecorder(cache, CollectionPath, TimeSpan.FromHours(1));
        recorder.Schedule(new LandingSnapshot(new long[] { 5 }, 5));

        recorder.Dispose();

        Assert.True(WaitUntil(() => cache.ReadLanding(CollectionPath) is not null), "no se escribió al cerrar");
    }

    [Fact]
    public void Schedule_AfterDispose_IsIgnored()
    {
        using var root = new TempRoot();
        var cache = new LocalCache(root.Path);
        var recorder = new LandingRecorder(cache, CollectionPath, TimeSpan.FromMilliseconds(20));
        recorder.Dispose();

        recorder.Schedule(new LandingSnapshot(new long[] { 5 }, 5));
        Thread.Sleep(200);

        Assert.Null(cache.ReadLanding(CollectionPath));
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            Thread.Sleep(25);
        }

        return condition();
    }

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "argos-landing-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
