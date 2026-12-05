using System.Windows.Media.Imaging;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Refresco inmediato tras editar metadatos (tarea 81): la rejilla reordena y refiltra con un solo
/// aviso agrupado, y la ficha y la vista previa releen los datos de las fotos mostradas.
/// </summary>
public class PhotosChangedRefreshTests
{
    [Fact]
    public async Task DateChange_WithDateOrder_ReordersAndRebuildsSpinesKeepingSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services)
        {
            Sort = PhotoSort.DateAsc,
            ReorderDelay = TimeSpan.Zero,
        };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        PhotoCell target = grid.Cells.First(cell => cell.FileName == "foto-1.jpg");
        long id = target.PhotoId;
        grid.SelectSingle(target);

        catalog.SetTaken(new[] { id }, "1970-01-01T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(id, grid.Current!.PhotoId);
        Assert.Single(grid.Selection);
        Assert.Equal(id, grid.Selection[0].PhotoId);
        Assert.Equal(id, grid.Cells[0].PhotoId);
        Assert.Contains(grid.Items, item => item is YearSpineCell spine && spine.Year == 1970);
        services.CloseCollection();
    }

    [Fact]
    public async Task RatingBelowActiveFilter_RemovesThePhotoFromTheGrid()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        long id = catalog.GetPhotoByPath("1989.08.11 Playa/foto-1.jpg")!.Id;
        catalog.SetRating(new[] { id }, 5);

        var grid = new PhotoGridViewModel(services) { ReorderDelay = TimeSpan.Zero };
        await grid.ApplyAsync(new PhotoFilter { MinRating = 5 });
        Assert.Single(grid.Cells);

        catalog.SetRating(new[] { id }, 3);
        services.RaisePhotosChanged(new[] { id });
        await grid.WaitForPhotosReorderAsync();

        Assert.Empty(grid.Cells);
        Assert.True(grid.IsEmpty);
        services.CloseCollection();
    }

    [Fact]
    public async Task SeveralNotices_Together_ReorderOnce()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        int reorders = 0;
        grid.DelayHook = _ =>
        {
            Interlocked.Increment(ref reorders);
            return Task.CompletedTask;
        };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        grid.ReorderDelayHook = (_, _) => gate.Task;

        long first = grid.Cells[0].PhotoId;
        long second = grid.Cells[1].PhotoId;
        services.RaisePhotosChanged(new[] { first });
        services.RaisePhotosChanged(new[] { second });
        gate.SetResult();
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(1, reorders);
        services.CloseCollection();
    }

    /// <summary>
    /// Tarea 157: una rejilla de la colección anterior que siga viva no reordena con la conexión
    /// cerrada al llegar un aviso de la colección nueva («ExecuteReader can only be called when
    /// the connection is open»).
    /// </summary>
    [Fact]
    public async Task GridOfAClosedCollection_IgnoresNoticesOfTheNewOne()
    {
        using var first = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(first);
        using var second = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(second);
        AppServices services = await BrowserTestSupport.OpenAsync(first);

        var grid = new PhotoGridViewModel(services) { ReorderDelay = TimeSpan.Zero, Sort = PhotoSort.DateAsc };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        long[] before = grid.Cells.Select(cell => cell.PhotoId).ToArray();

        await services.OpenCollectionAsync(second.Root);
        services.RaisePhotosChanged(before);
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(before, grid.Cells.Select(cell => cell.PhotoId).ToArray());
        Assert.Empty(((FakeDialogService)services.Dialogs).Errors);
        services.CloseCollection();
    }

    [Fact]
    public async Task NoticeForAPhotoOutsideTheFilter_DoesNotReorder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        long visible = catalog.GetPhotoByPath("1989.08.11 Playa/foto-1.jpg")!.Id;
        long outside = catalog.GetPhotoByPath("1989.08.11 Playa/foto-2.jpg")!.Id;
        catalog.SetRating(new[] { visible }, 5);
        catalog.SetRating(new[] { outside }, 3);

        var grid = new PhotoGridViewModel(services) { ReorderDelay = TimeSpan.Zero };
        await grid.ApplyAsync(new PhotoFilter { MinRating = 5 });
        PhotoCell only = Assert.Single(grid.Cells);

        int reorders = 0;
        grid.DelayHook = _ =>
        {
            Interlocked.Increment(ref reorders);
            return Task.CompletedTask;
        };
        grid.ReorderDelayHook = (_, _) => Task.CompletedTask;

        services.RaisePhotosChanged(new[] { outside });
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(0, reorders);
        Assert.Same(only, Assert.Single(grid.Cells));
        services.CloseCollection();
    }

    [Fact]
    public async Task InfoPanel_RefreshesWhenASelectedPhotoChanges()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;

        using var panel = new InfoPanelViewModel(services) { Dispatcher = null };
        panel.Show(new[] { id });
        Assert.Equal(0, panel.Rating);

        catalog.SetRating(new[] { id }, 4);
        services.RaisePhotosChanged(new[] { id });

        Assert.Equal(4, panel.Rating);
        services.CloseCollection();
    }

    [Fact]
    public async Task PreviewPanel_RefreshesTheHeaderDateOfAShownPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;

        using var panel = new PreviewPanelViewModel(services) { Dispatcher = null };
        panel.ThumbnailHook = _ => null;
        panel.DecodeHook = (_, _, _) => Task.FromResult<BitmapSource?>(null);
        panel.Show(new[] { new PreviewItem(id, "1.jpg") { FolderRelPath = "A", FolderName = "A" } });
        Assert.Null(panel.HeaderDate);

        catalog.SetTaken(new[] { id }, "1975-01-01T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await panel.WaitForHeaderRefreshAsync();

        Assert.Equal("1975", panel.HeaderDate);
        services.CloseCollection();
    }

    [Fact]
    public async Task DateChange_WithSeveralSelected_KeepsTheWholeSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services)
        {
            Sort = PhotoSort.DateAsc,
            ReorderDelay = TimeSpan.Zero,
        };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        PhotoCell first = grid.Cells[0];
        PhotoCell second = grid.Cells[1];
        grid.SelectSingle(first);
        grid.ToggleSelection(second);

        catalog.SetTaken(new[] { second.PhotoId }, "1970-01-01T00:00:00");
        services.RaisePhotosChanged(new[] { second.PhotoId });
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(2, grid.Selection.Count);
        Assert.Contains(grid.Selection, cell => cell.PhotoId == first.PhotoId);
        Assert.Contains(grid.Selection, cell => cell.PhotoId == second.PhotoId);
        Assert.Equal(second.PhotoId, grid.Current!.PhotoId);
        services.CloseCollection();
    }

    [Fact]
    public async Task Dispose_StopsReactingToPhotosChanged()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services)
        {
            Sort = PhotoSort.DateAsc,
            ReorderDelay = TimeSpan.Zero,
        };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        long first = grid.Cells[0].PhotoId;
        grid.Dispose();

        catalog.SetTaken(new[] { first }, "1970-01-01T00:00:00");
        services.RaisePhotosChanged(new[] { first });
        await Task.Delay(250);

        Assert.DoesNotContain(grid.Items, item => item is YearSpineCell spine && spine.Year == 1970);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reorder_ClearsTheScrollAnchorWhenTheViewDoesNotConsumeIt()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services)
        {
            Sort = PhotoSort.DateAsc,
            ReorderDelay = TimeSpan.Zero,
        };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        long id = grid.Cells[0].PhotoId;

        catalog.SetTaken(new[] { id }, "1970-01-01T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await grid.WaitForPhotosReorderAsync();

        Assert.Null(grid.ScrollAnchorId);
        services.CloseCollection();
    }

    [Fact]
    public async Task PhotoThatNowMatchesTheFilter_EntersTheGrid()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        long visible = catalog.GetPhotoByPath("1989.08.11 Playa/foto-1.jpg")!.Id;
        long entering = catalog.GetPhotoByPath("1989.08.11 Playa/foto-2.jpg")!.Id;
        catalog.SetRating(new[] { visible }, 5);
        catalog.SetRating(new[] { entering }, 3);

        var grid = new PhotoGridViewModel(services) { ReorderDelay = TimeSpan.Zero };
        await grid.ApplyAsync(new PhotoFilter { MinRating = 5 });
        Assert.Single(grid.Cells);

        catalog.SetRating(new[] { entering }, 5);
        services.RaisePhotosChanged(new[] { entering });
        await grid.WaitForPhotosReorderAsync();

        Assert.Equal(2, grid.Cells.Count);
        Assert.Contains(grid.Cells, cell => cell.PhotoId == entering);
        services.CloseCollection();
    }
    [Fact]
    public async Task RatingChange_WithOnlyAFolderFilter_DoesNotRequeryTheGrid()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var grid = new PhotoGridViewModel(services) { ReorderDelay = TimeSpan.Zero };
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });
        int reorders = 0;
        grid.DelayHook = _ =>
        {
            Interlocked.Increment(ref reorders);
            return Task.CompletedTask;
        };

        long id = grid.Cells[0].PhotoId;
        catalog.SetRating(new[] { id }, 4);
        services.RaisePhotosChanged(new[] { id });
        await Task.Delay(250);

        Assert.Equal(0, reorders);
        Assert.Equal(4, grid.Cells[0].Rating);
        services.CloseCollection();
    }

    [Fact]
    public async Task InfoPanel_DoesNotRewriteTheNoteItIsEditing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long id = services.Session!.Db.Catalog.GetPhotos().Single().Id;

        using var panel = new InfoPanelViewModel(services) { Dispatcher = null };
        panel.Show(new[] { id });
        panel.Note = "hola ";
        panel.SetNote(panel.Note);

        Assert.Equal("hola ", panel.Note);
        services.CloseCollection();
    }
}
