using System.IO;
using System.Text;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Storage;
using Argos.Core.Tests.Imaging;
using Xunit;

namespace Argos.Core.Tests.Scanning;

public class CollectionScannerTests
{
    [Fact]
    public async Task ScanAddsImagesAndCreatesFoldersSkippingIgnored()
    {
        using var tmp = ScanTempDir.Create();
        tmp.Session.Db.Catalog.SetSetting("ignored_folder_names", "raw");
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("B/C/3.jpg");
        tmp.WriteJpeg("_argos/x.jpg");
        tmp.WriteJpeg("raw/4.jpg");
        tmp.WriteJpeg(".oculta/5.jpg");

        var scanner = new CollectionScanner(tmp.Session);
        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(3, report.Added);
        Assert.Equal(0, report.Failed);
        Assert.Equal(3, tmp.Session.Db.Catalog.GetPhotos().Count);

        HashSet<string> folders = tmp.Session.Db.Catalog.GetFolders()
            .Select(folder => folder.RelPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("A", folders);
        Assert.Contains("B", folders);
        Assert.Contains("B/C", folders);
        Assert.DoesNotContain("raw", folders);
        Assert.DoesNotContain(".oculta", folders);
        Assert.DoesNotContain("_argos", folders);
    }

    [Fact]
    public async Task SecondScanWithoutChangesCountsUnchanged()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        string folder = tmp.PathOf("album");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 1000; i++)
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.jpg"), jpeg);

        var scanner = new CollectionScanner(tmp.Session);
        ScanReport first = await scanner.ScanAsync(null, CancellationToken.None);
        Assert.Equal(1000, first.Added);

        ScanReport second = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1000, second.Unchanged);
        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Failed);
    }

    [Fact]
    public async Task OutdatedRawReaderRereadsUnchangedRawsOnce()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        Directory.CreateDirectory(tmp.PathOf("A"));
        Synthetic.WriteRawWithEmbeddedJpeg(tmp.PathOf("A/2.dng"), 200, 150, orientation: 1,
            previewTaken: "2026:02:23 01:29:12", containerTaken: "1996:01:01 00:00:00");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        tmp.Session.Db.Catalog.SetSetting("scan.rawReaderVersion", "1");

        ScanReport reread = await scanner.ScanAsync(null, CancellationToken.None);
        ScanReport after = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, reread.Unchanged);
        Assert.Equal(1, reread.Updated);
        Assert.Equal(2, after.Unchanged);
        Assert.Equal(0, after.Updated);
        Assert.Equal("1996-01-01T00:00:00", tmp.Session.Db.Catalog.GetPhotoByPath("A/2.dng")!.Taken);
    }

    [Fact]
    public async Task ScanWaitsForCatalogGateHeldByAnotherThread()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task holder = Task.Run(() =>
        {
            lock (CatalogGate.Lock)
            {
                held.Set();
                release.Wait();
            }
        });
        held.Wait();

        Task<ScanReport> scan = Task.Run(() => scanner.ScanAsync(null, CancellationToken.None));
        bool finishedWhileHeld = scan.Wait(TimeSpan.FromMilliseconds(300));
        release.Set();
        await holder;
        ScanReport report = await scan;

        Assert.False(finishedWhileHeld);
        Assert.Equal(1, report.Added);
    }

    [Fact]
    public async Task RenameIsReconciledAsMoveKeepingIdAndRating()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);

        Photo original = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        tmp.Session.Db.Catalog.SetRating(new[] { original.Id }, 5);

        Directory.CreateDirectory(tmp.PathOf("B"));
        File.Move(tmp.PathOf("A/1.jpg"), tmp.PathOf("B/uno.jpg"));

        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, report.Moved);
        Assert.Equal(0, report.Added);
        Assert.Equal(0, report.MarkedMissing);
        Photo? moved = tmp.Session.Db.Catalog.GetPhotoByPath("B/uno.jpg");
        Assert.NotNull(moved);
        Assert.Equal(original.Id, moved!.Id);
        Assert.Equal(5, moved.Rating);
        Assert.Null(tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg"));
    }

    [Fact]
    public async Task DeletedFileIsMarkedMissingAndRestoredWithSameId()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);

        Photo before = tmp.Session.Db.Catalog.GetPhotoByPath("A/2.jpg")!;
        byte[] bytes = File.ReadAllBytes(tmp.PathOf("A/2.jpg"));

        File.Delete(tmp.PathOf("A/2.jpg"));
        ScanReport deleted = await scanner.ScanAsync(null, CancellationToken.None);
        Assert.Equal(1, deleted.MarkedMissing);
        Assert.True(tmp.Session.Db.Catalog.GetPhoto(before.Id)!.Missing);

        File.WriteAllBytes(tmp.PathOf("A/2.jpg"), bytes);
        File.SetLastWriteTimeUtc(tmp.PathOf("A/2.jpg"), DateTime.UtcNow.AddSeconds(5));
        await scanner.ScanAsync(null, CancellationToken.None);

        Photo after = tmp.Session.Db.Catalog.GetPhoto(before.Id)!;
        Assert.False(after.Missing);
        Assert.Equal(before.Id, after.Id);
    }

    [Fact]
    public async Task MissingPhotoReappearsWithAnotherNameAndIsMoved()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo original = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        byte[] bytes = File.ReadAllBytes(tmp.PathOf("A/1.jpg"));

        File.Delete(tmp.PathOf("A/1.jpg"));
        await scanner.ScanAsync(null, CancellationToken.None);
        Assert.True(tmp.Session.Db.Catalog.GetPhoto(original.Id)!.Missing);

        tmp.WriteBytes("B/otro.jpg", bytes);
        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, report.Moved);
        Assert.Equal(0, report.Added);
        Photo moved = tmp.Session.Db.Catalog.GetPhoto(original.Id)!;
        Assert.Equal("B/otro.jpg", moved.RelPath);
        Assert.False(moved.Missing);
    }

    [Fact]
    public async Task RewrittenFileIsUpdatedWithNewHashAndDimensions()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("B/C/3.jpg", width: 40, height: 30);
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo before = tmp.Session.Db.Catalog.GetPhotoByPath("B/C/3.jpg")!;

        tmp.WriteJpeg("B/C/3.jpg", width: 80, height: 50);
        File.SetLastWriteTimeUtc(tmp.PathOf("B/C/3.jpg"), DateTime.UtcNow.AddSeconds(5));

        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);
        Photo after = tmp.Session.Db.Catalog.GetPhotoByPath("B/C/3.jpg")!;

        Assert.Equal(1, report.Updated);
        Assert.Equal(before.Id, after.Id);
        Assert.NotEqual(before.ContentHash, after.ContentHash);
        Assert.Equal(80, after.Width);
        Assert.Equal(50, after.Height);
    }

    [Fact]
    public async Task CorruptFileFailsWithoutStoppingTheScan()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("buena.jpg");
        tmp.WriteBytes("mala.jpg", Encoding.UTF8.GetBytes("esto no es un jpeg"));

        var scanner = new CollectionScanner(tmp.Session);
        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, report.Added);
        Assert.Equal(1, report.Failed);
        Assert.Contains(report.Errors, error => error.StartsWith("mala.jpg:", StringComparison.Ordinal));
        Assert.Null(tmp.Session.Db.Catalog.GetPhotoByPath("mala.jpg"));
    }

    [Fact]
    public async Task ErrorsAreCappedAtTwoHundred()
    {
        using var tmp = ScanTempDir.Create();
        byte[] garbage = Encoding.UTF8.GetBytes("esto no es un jpeg");
        for (int i = 0; i < 250; i++)
            tmp.WriteBytes($"m{i:D3}.jpg", garbage);

        ScanReport report = await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);

        Assert.Equal(250, report.Failed);
        Assert.Equal(200, report.Errors.Count);
    }

    [Fact]
    public async Task ScanFolderDoesNotMarkOtherFoldersMissing()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo inA = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;

        File.Delete(tmp.PathOf("B/2.jpg"));
        ScanReport report = await scanner.ScanFolderAsync("B", null, CancellationToken.None);

        Assert.Equal(1, report.MarkedMissing);
        Assert.False(tmp.Session.Db.Catalog.GetPhoto(inA.Id)!.Missing);
    }

    [Fact]
    public async Task InaccessibleFolderIsReportedAndDoesNotMarkItsPhotosMissing()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo inB = tmp.Session.Db.Catalog.GetPhotoByPath("B/2.jpg")!;

        using (DeniedDirectory.DenyRead(tmp.PathOf("B")))
        {
            ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

            Assert.True(report.Failed >= 1);
            Assert.Contains(report.Errors, error => error.StartsWith("B:", StringComparison.OrdinalIgnoreCase));
            Assert.False(tmp.Session.Db.Catalog.GetPhoto(inB.Id)!.Missing);
        }
    }

    [Fact]
    public async Task InaccessibleRootFailsWithoutMarkingAnything()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;

        using (DeniedDirectory.DenyRead(tmp.Root))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => scanner.ScanAsync(null, CancellationToken.None));
            Assert.False(tmp.Session.Db.Catalog.GetPhoto(photo.Id)!.Missing);
        }
    }

    [Fact]
    public async Task AmbiguousDonorMovesOneAndLeavesTheOtherMissing()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        tmp.WriteBytes("A/1.jpg", jpeg);
        tmp.WriteBytes("A/2.jpg", jpeg);
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo first = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Photo second = tmp.Session.Db.Catalog.GetPhotoByPath("A/2.jpg")!;

        File.Delete(tmp.PathOf("A/1.jpg"));
        File.Delete(tmp.PathOf("A/2.jpg"));
        await scanner.ScanAsync(null, CancellationToken.None);

        tmp.WriteBytes("C/3.jpg", jpeg);
        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, report.Moved);
        Assert.Equal(0, report.Added);
        Photo moved = tmp.Session.Db.Catalog.GetPhotoByPath("C/3.jpg")!;
        Assert.Equal(first.Id, moved.Id);
        Assert.False(moved.Missing);
        Assert.True(tmp.Session.Db.Catalog.GetPhoto(second.Id)!.Missing);
    }

    [Fact]
    public async Task CancellationInTheMiddleEndsCancelled()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        string folder = tmp.PathOf("album");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 1500; i++)
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.jpg"), jpeg);

        var scanner = new CollectionScanner(tmp.Session);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(null, cts.Token));
    }

    [Fact]
    public async Task PhotosChangedReportsAddedIdsInBatchesOfAtMost500()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        string folder = tmp.PathOf("album");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 510; i++)
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.jpg"), jpeg);

        var scanner = new CollectionScanner(tmp.Session);
        var collector = new ChangeCollector();
        scanner.PhotosChanged += collector.OnChanged;

        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(510, report.Added);
        Assert.True(collector.Batches.All(batch => batch <= 500));
        Assert.Equal(510, collector.Ids.Count);
    }

    [Fact]
    public async Task DetectChangesAsyncCountsNoveltiesOnReadOnlyCatalogWithoutWriting()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg", width: 40);
        tmp.WriteJpeg("A/2.jpg", width: 41);
        tmp.WriteJpeg("A/3.jpg", width: 42);
        tmp.WriteJpeg("A/4.jpg", width: 43);
        await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);
        tmp.Session.Dispose();

        // Novedades en disco: una nueva, una cambiada, una movida y una desaparecida.
        tmp.WriteJpeg("A/1.jpg", width: 50);
        File.SetLastWriteTimeUtc(tmp.PathOf("A/1.jpg"), DateTime.UtcNow.AddSeconds(5));
        Directory.CreateDirectory(tmp.PathOf("B"));
        File.Move(tmp.PathOf("A/2.jpg"), tmp.PathOf("B/2.jpg"));
        File.Delete(tmp.PathOf("A/3.jpg"));
        tmp.WriteJpeg("A/5.jpg", width: 44);
        tmp.WriteBytes("A/mala.jpg", Encoding.UTF8.GetBytes("esto no es un jpeg"));

        using var readOnly = CollectionSession.Open(tmp.Root, new CollectionOpenOptions(ForceReadOnly: true));
        Assert.True(readOnly.ReadOnly);
        HashSet<string> before = SnapshotArgos(tmp);

        ScanChanges changes = await new CollectionScanner(readOnly).DetectChangesAsync(CancellationToken.None);

        Assert.Equal(1, changes.Added);
        Assert.Equal(1, changes.Updated);
        Assert.Equal(1, changes.Moved);
        Assert.Equal(1, changes.Missing);
        Assert.Equal(1, changes.Failed);
        Assert.True(changes.HasChanges);
        Assert.Equal(before, SnapshotArgos(tmp));
    }

    [Fact]
    public async Task ScanWritesNothingOutsideArgos()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        HashSet<string> before = Snapshot(tmp.Root);

        await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);

        Assert.Equal(before, Snapshot(tmp.Root));
    }

    [Fact]
    public async Task ImmediateCancellationEndsCancelled()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(null, cts.Token));
    }

    [Fact]
    public async Task ScanOnReadOnlySessionThrows()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        await new CollectionScanner(tmp.Session).ScanAsync(null, CancellationToken.None);

        using var readOnly = CollectionSession.Open(tmp.Root);
        Assert.True(readOnly.ReadOnly);

        var scanner = new CollectionScanner(readOnly);
        await Assert.ThrowsAsync<ReadOnlyCatalogException>(() => scanner.ScanAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task ScanReportsProgressWithFolders()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var progress = new RecordingProgress();

        await new CollectionScanner(tmp.Session).ScanAsync(progress, CancellationToken.None);

        Assert.NotEmpty(progress.Items);
        Assert.Contains(progress.Items, item => item.CurrentFolder == "A");
        Assert.Contains(progress.Items, item => item.CurrentFolder == "B");
    }

    [Fact]
    public async Task ScanOf1200FilesReportsProgressInBatchesEndingAtTotal()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        string folder = tmp.PathOf("album");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 1200; i++)
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.jpg"), jpeg);

        var scanner = new CollectionScanner(tmp.Session);
        var collector = new ChangeCollector();
        scanner.PhotosChanged += collector.OnChanged;
        var progress = new RecordingProgress();

        ScanReport report = await scanner.ScanAsync(progress, CancellationToken.None);

        Assert.Equal(1200, report.Added);
        Assert.True(collector.Batches.Count >= 3, $"PhotosChanged se disparó {collector.Batches.Count} veces.");
        Assert.True(collector.Batches.All(batch => batch <= 500));

        int[] processed = progress.Items.Select(item => item.FilesProcessed).ToArray();
        Assert.Equal(1200, processed[^1]);
        Assert.Contains(processed, value => value > 0 && value < 1200);
        for (int i = 1; i < processed.Length; i++)
            Assert.True(processed[i] >= processed[i - 1], $"FilesProcessed bajó en la posición {i}.");
    }

    [Fact]
    public async Task CancellingAfterFirstBatchKeepsWrittenPhotos()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        string folder = tmp.PathOf("album");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < 1200; i++)
            File.WriteAllBytes(Path.Combine(folder, $"f{i:D4}.jpg"), jpeg);

        using var cts = new CancellationTokenSource();
        var progress = new ActionProgress(value =>
        {
            if (value.FilesProcessed >= 500)
                cts.Cancel();
        });

        var scanner = new CollectionScanner(tmp.Session);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(progress, cts.Token));

        int written = tmp.Session.Db.Catalog.GetPhotos().Count;
        Assert.True(written >= 500, $"Solo se escribieron {written} fotos al cancelar.");
    }

    [Fact]
    public async Task RenamesInLaterBatchAreStillMovesKeepingIds()
    {
        using var tmp = ScanTempDir.Create();
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        for (int i = 0; i < 600; i++)
            tmp.WriteBytes($"orig/o{i:D3}.jpg", UniqueContent(jpeg, i));

        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);

        const int renamed = 5;
        var idsByHash = new Dictionary<string, long>();
        for (int i = 0; i < renamed; i++)
        {
            Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath($"orig/o{i:D3}.jpg")!;
            idsByHash[photo.ContentHash] = photo.Id;
            tmp.WriteBytes($"a/r{i}.jpg", File.ReadAllBytes(tmp.PathOf($"orig/o{i:D3}.jpg")));
            File.Delete(tmp.PathOf($"orig/o{i:D3}.jpg"));
        }

        // La carpeta `z` se recorre antes que `a`: las 520 altas llenan la primera tanda y
        // los renombrados caen en la segunda, lejos de sus donantes.
        for (int i = 0; i < 520; i++)
            tmp.WriteBytes($"z/n{i:D3}.jpg", UniqueContent(jpeg, 10_000 + i));

        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(520, report.Added);
        Assert.Equal(renamed, report.Moved);
        Assert.Equal(0, report.MarkedMissing);
        for (int i = 0; i < renamed; i++)
        {
            Photo moved = tmp.Session.Db.Catalog.GetPhotoByPath($"a/r{i}.jpg")!;
            Assert.Equal(idsByHash[moved.ContentHash], moved.Id);
            Assert.False(moved.Missing);
        }
    }

    [Fact]
    public async Task RenameFolderKeepsPhotoIdsRatingsAndSubfolders()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/raw/2.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo first = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Photo second = tmp.Session.Db.Catalog.GetPhotoByPath("A/raw/2.jpg")!;
        tmp.Session.Db.Catalog.SetRating(new[] { first.Id }, 5);

        Directory.Move(tmp.PathOf("A"), tmp.PathOf("B"));
        bool renamed = scanner.RenameFolder("A", "B");

        Assert.True(renamed);
        Photo? movedFirst = tmp.Session.Db.Catalog.GetPhotoByPath("B/1.jpg");
        Photo? movedSecond = tmp.Session.Db.Catalog.GetPhotoByPath("B/raw/2.jpg");
        Assert.NotNull(movedFirst);
        Assert.NotNull(movedSecond);
        Assert.Equal(first.Id, movedFirst!.Id);
        Assert.Equal(second.Id, movedSecond!.Id);
        Assert.Equal(5, movedFirst.Rating);
        Assert.Null(tmp.Session.Db.Catalog.GetFolder("A"));
        Assert.NotNull(tmp.Session.Db.Catalog.GetFolder("B"));
    }

    [Fact]
    public async Task RenameFolderMergesWithExistingNewFolderKeepingOldId()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo oldPhoto = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        tmp.Session.Db.Catalog.SetRating(new[] { oldPhoto.Id }, 4);

        // Un escaneo previo ya dio de alta la carpeta nueva con la misma foto.
        tmp.WriteJpeg("B/1.jpg");
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo added = tmp.Session.Db.Catalog.GetPhotoByPath("B/1.jpg")!;
        Assert.NotEqual(oldPhoto.Id, added.Id);

        bool renamed = scanner.RenameFolder("A", "B");

        Assert.True(renamed);
        IReadOnlyList<Photo> inB = tmp.Session.Db.Catalog.GetPhotosInFolder(
            tmp.Session.Db.Catalog.GetFolder("B")!.Id, recursive: true);
        Photo survivor = Assert.Single(inB);
        Assert.Equal(oldPhoto.Id, survivor.Id);
        Assert.Equal(4, survivor.Rating);
        Assert.Null(tmp.Session.Db.Catalog.GetFolder("A"));
    }

    [Fact]
    public async Task FullScanAfterFolderRenameRemovesOldFolderAndKeepsData()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo before = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        tmp.Session.Db.Catalog.SetRating(new[] { before.Id }, 3);

        Directory.Move(tmp.PathOf("A"), tmp.PathOf("B"));
        ScanReport report = await scanner.ScanAsync(null, CancellationToken.None);

        Assert.Equal(1, report.Moved);
        Photo? after = tmp.Session.Db.Catalog.GetPhotoByPath("B/1.jpg");
        Assert.NotNull(after);
        Assert.Equal(before.Id, after!.Id);
        Assert.Equal(3, after.Rating);
        Assert.Null(tmp.Session.Db.Catalog.GetFolder("A"));
        Assert.Contains(tmp.Session.Db.Catalog.GetFolders(), folder => folder.RelPath == "B");
    }

    [Fact]
    public async Task RenameFolderUpdatesTheCaseOfThePath()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;

        bool renamed = scanner.RenameFolder("A", "a");

        Assert.True(renamed);
        Assert.NotNull(tmp.Session.Db.Catalog.GetFolder("a"));
        Photo? moved = tmp.Session.Db.Catalog.GetPhotoByPath("a/1.jpg");
        Assert.NotNull(moved);
        Assert.Equal(photo.Id, moved!.Id);
    }

    [Fact]
    public async Task RenameFolderKeepsNotePlaceAndCover()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Folder folder = tmp.Session.Db.Catalog.GetFolder("A")!;
        long placeId = tmp.Session.Db.Catalog.EnsurePlace(new[] { "Lugar de prueba" });
        tmp.Session.Db.Catalog.SetFolderNote(folder.Id, "nota de la carpeta");
        tmp.Session.Db.Catalog.SetFolderPlace(folder.Id, placeId);
        tmp.Session.Db.Catalog.SetFolderCover(folder.Id, photo.Id);

        Directory.Move(tmp.PathOf("A"), tmp.PathOf("B"));
        scanner.RenameFolder("A", "B");

        Folder renamed = tmp.Session.Db.Catalog.GetFolder("B")!;
        Assert.Equal(folder.Id, renamed.Id);
        Assert.Equal("nota de la carpeta", renamed.Note);
        Assert.Equal(placeId, renamed.PlaceId);
        Assert.Equal(photo.Id, renamed.CoverPhotoId);
    }

    [Fact]
    public async Task FullScanAfterRenameKeepsFolderNotePlaceAndCover()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/raw/2.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo photo = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Folder folder = tmp.Session.Db.Catalog.GetFolder("A")!;
        long placeId = tmp.Session.Db.Catalog.EnsurePlace(new[] { "Lugar de prueba" });
        tmp.Session.Db.Catalog.SetFolderNote(folder.Id, "nota de la carpeta");
        tmp.Session.Db.Catalog.SetFolderPlace(folder.Id, placeId);
        tmp.Session.Db.Catalog.SetFolderCover(folder.Id, photo.Id);

        Directory.Move(tmp.PathOf("A"), tmp.PathOf("B"));
        await scanner.ScanAsync(null, CancellationToken.None);

        Folder renamed = tmp.Session.Db.Catalog.GetFolder("B")!;
        Assert.Equal("nota de la carpeta", renamed.Note);
        Assert.Equal(placeId, renamed.PlaceId);
        Assert.Equal(photo.Id, renamed.CoverPhotoId);
        Assert.Null(tmp.Session.Db.Catalog.GetFolder("A"));
    }

    [Fact]
    public async Task MarkFolderMissingMarksAllPhotosWithoutDeletingData()
    {
        using var tmp = ScanTempDir.Create();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/raw/2.jpg");
        tmp.WriteJpeg("B/3.jpg");
        var scanner = new CollectionScanner(tmp.Session);
        await scanner.ScanAsync(null, CancellationToken.None);
        Photo first = tmp.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Photo second = tmp.Session.Db.Catalog.GetPhotoByPath("A/raw/2.jpg")!;
        Photo other = tmp.Session.Db.Catalog.GetPhotoByPath("B/3.jpg")!;

        int marked = scanner.MarkFolderMissing("A");

        Assert.Equal(2, marked);
        Assert.True(tmp.Session.Db.Catalog.GetPhoto(first.Id)!.Missing);
        Assert.True(tmp.Session.Db.Catalog.GetPhoto(second.Id)!.Missing);
        Assert.False(tmp.Session.Db.Catalog.GetPhoto(other.Id)!.Missing);
    }

    /// <summary>JPEG válido con bytes finales distintos, para que cada fichero tenga su propia huella.</summary>
    private static byte[] UniqueContent(byte[] jpeg, int seed) =>
        jpeg.Concat(BitConverter.GetBytes(seed)).ToArray();

    private static HashSet<string> Snapshot(string root)
    {
        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, path);
            if (relative.Equals("_argos", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("_argos" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            snapshot.Add(relative);
        }
        return snapshot;
    }

    /// <summary>Contenido de las bases de `_argos`; se ignora el `-shm`, que puede tocar el lector.</summary>
    private static HashSet<string> SnapshotArgos(ScanTempDir tmp)
    {
        string argosDir = Path.Combine(tmp.Root, "_argos");
        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(argosDir, "*", SearchOption.AllDirectories))
        {
            if (path.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                continue;
            string relative = Path.GetRelativePath(argosDir, path);
            byte[] content;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                content = memory.ToArray();
            }
            snapshot.Add(relative + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)));
        }
        return snapshot;
    }
}
