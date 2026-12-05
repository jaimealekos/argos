using System.IO;
using Argos.Core.Scanning;
using Xunit;

namespace Argos.Core.Tests.Scanning;

public class CollectionWatcherTests
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task CreatingAFileReportsItsFolder()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        File.WriteAllText(dir.PathOf("A/1.jpg"), "x");

        FolderChangeBatch result = await batch;
        Assert.Contains("A", result.ChangedFolders);
        Assert.Empty(result.Renamed);
        Assert.Empty(result.Deleted);
        Assert.False(result.Overflow);
    }

    [Fact]
    public async Task RenamingAFolderReportsOldAndNew()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        Directory.Move(dir.PathOf("A"), dir.PathOf("B"));

        FolderChangeBatch result = await batch;
        Assert.Contains(("A", "B"), result.Renamed);
    }

    [Fact]
    public async Task ChainedRenamesInTheSameBatchAreReduced()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        Directory.Move(dir.PathOf("A"), dir.PathOf("B"));
        Directory.Move(dir.PathOf("B"), dir.PathOf("C"));

        FolderChangeBatch result = await batch;
        Assert.Equal(new[] { ("A", "C") }, result.Renamed);
    }

    [Fact]
    public async Task DeletingAFolderWithSubfolderReportsOnlyTheTopFolder()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A/raw"));
        File.WriteAllText(dir.PathOf("A/raw/1.jpg"), "x");
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        Directory.Delete(dir.PathOf("A"), recursive: true);

        FolderChangeBatch result = await batch;
        Assert.Equal(new[] { "A" }, result.Deleted);
        Assert.DoesNotContain("A\\raw", result.ChangedFolders);
        Assert.DoesNotContain("A", result.ChangedFolders);
    }

    [Fact]
    public async Task ChangesUnderArgosAreIgnored()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("_argos"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        File.WriteAllText(dir.PathOf("_argos/argos.db"), "x");

        await Assert.ThrowsAsync<TimeoutException>(() => batch.WaitAsync(TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task ChangesAfterDisposeAreNotReported()
    {
        using var dir = new TempWatchDir();
        CollectionWatcher watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);
        watcher.Dispose();

        File.WriteAllText(dir.PathOf("nueva.jpg"), "x");

        await Assert.ThrowsAsync<TimeoutException>(() => batch.WaitAsync(TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task DeletingALooseFileReportsItsFolderAndNotADeletedFolder()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        File.WriteAllText(dir.PathOf("A/1.jpg"), "x");
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        File.Delete(dir.PathOf("A/1.jpg"));

        FolderChangeBatch result = await batch;
        Assert.Contains("A", result.ChangedFolders);
        Assert.Empty(result.Deleted);
    }

    [Fact]
    public async Task TemporaryFilesAreIgnored()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        File.WriteAllText(dir.PathOf("A/~temp.jpg"), "x");
        File.WriteAllText(dir.PathOf("A/foto.tmp"), "x");
        File.WriteAllText(dir.PathOf("A/.oculta.jpg"), "x");

        await Assert.ThrowsAsync<TimeoutException>(() => batch.WaitAsync(TimeSpan.FromMilliseconds(600)));
    }

    [Fact]
    public async Task BufferOverflowReportsAnEmptyOverflowBatch()
    {
        using var dir = new TempWatchDir();
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        watcher.SimulateErrorForTest(new InternalBufferOverflowException());

        FolderChangeBatch result = await batch;
        Assert.True(result.Overflow);
        Assert.Empty(result.ChangedFolders);
        Assert.Empty(result.Renamed);
        Assert.Empty(result.Deleted);
    }

    [Fact]
    public async Task FolderDeletedAndRecreatedInTheSameBatchIsAChange()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("A"));
        File.WriteAllText(dir.PathOf("A/1.jpg"), "x");
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        Directory.Delete(dir.PathOf("A"), recursive: true);
        Directory.CreateDirectory(dir.PathOf("A"));
        File.WriteAllText(dir.PathOf("A/2.jpg"), "x");

        FolderChangeBatch result = await batch;
        Assert.Contains("A", result.ChangedFolders);
        Assert.DoesNotContain("A", result.Deleted);
    }

    [Fact]
    public async Task RenameFromIgnoredNameIsTreatedAsCreation()
    {
        using var dir = new TempWatchDir();
        Directory.CreateDirectory(dir.PathOf("~t"));
        using var watcher = dir.Watch();
        Task<FolderChangeBatch> batch = NextBatch(watcher);

        Directory.Move(dir.PathOf("~t"), dir.PathOf("B"));

        FolderChangeBatch result = await batch;
        Assert.Contains("B", result.ChangedFolders);
        Assert.Empty(result.Renamed);
    }

    private static async Task<FolderChangeBatch> NextBatch(CollectionWatcher watcher)
    {
        var source = new TaskCompletionSource<FolderChangeBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, batch) => source.TrySetResult(batch);
        watcher.Start();
        try
        {
            return await source.Task.WaitAsync(Timeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("El vigilante no avisó de ningún lote en 5 s.");
        }
    }

    private sealed class TempWatchDir : IDisposable
    {
        public string Root { get; } =
            Path.Combine(Path.GetTempPath(), "argos-watch-" + Guid.NewGuid().ToString("N"));

        public TempWatchDir() => Directory.CreateDirectory(Root);

        public string PathOf(string relative) =>
            Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        public CollectionWatcher Watch() => new(Root, Quiet);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Un fichero aún bloqueado no debe hacer fallar la prueba.
            }
        }
    }
}
