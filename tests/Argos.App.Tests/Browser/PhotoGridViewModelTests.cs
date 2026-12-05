using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

public class PhotoGridViewModelTests
{
    [Fact]
    public async Task ApplyAsync_FolderScope_ReturnsPhotosInNaturalOrder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa", IncludeSubfolders = true });

        Assert.Equal(3, grid.Cells.Count);
        Assert.Equal(new[] { "foto-1.jpg", "foto-2.jpg", "foto-10.jpg" },
            grid.Cells.Select(cell => cell.FileName).ToArray());
        Assert.Contains("3", grid.ResultText);
        services.CloseCollection();
    }

    [Fact]
    public async Task SortText_ShowsTheDirectionOfEachSort()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        using var grid = new PhotoGridViewModel(services);

        grid.Sort = PhotoSort.FolderThenName;
        Assert.Equal("Nombre (A-Z)", grid.SortText);
        grid.Sort = PhotoSort.FolderThenNameDesc;
        Assert.Equal("Nombre (Z-A)", grid.SortText);
        grid.Sort = PhotoSort.DateAsc;
        Assert.Equal("Fecha (antiguas primero)", grid.SortText);
        grid.Sort = PhotoSort.DateDesc;
        Assert.Equal("Fecha (recientes primero)", grid.SortText);
        grid.Sort = PhotoSort.RatingDesc;
        Assert.Equal("Valoración (más primero)", grid.SortText);
        grid.Sort = PhotoSort.RatingAsc;
        Assert.Equal("Valoración (menos primero)", grid.SortText);
        grid.Sort = PhotoSort.Relevance;
        Assert.Equal("Parecido", grid.SortText);

        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_Twice_AppliesOnlySecondResult()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        Task first = grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });
        Task second = grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1992.02.00 Nieve" });
        await Task.WhenAll(first, second);

        Assert.Equal(2, grid.Cells.Count);
        Assert.All(grid.Cells, cell => Assert.StartsWith("nieve-", cell.FileName));
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_FirstQueryFinishesLast_DiscardsItsResult()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        var firstStarted = new TaskCompletionSource();
        var secondFinished = new TaskCompletionSource();
        grid.DelayHook = async filter =>
        {
            if (filter.FolderRelPath == "1989.08.11 Playa")
            {
                firstStarted.SetResult();
                await secondFinished.Task;
            }
            else
            {
                await firstStarted.Task;
                secondFinished.SetResult();
            }
        };

        Task first = grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });
        await firstStarted.Task;
        Task second = grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1992.02.00 Nieve" });
        await Task.WhenAll(first, second);

        Assert.Equal(2, grid.Cells.Count);
        Assert.All(grid.Cells, cell => Assert.StartsWith("nieve-", cell.FileName));
        services.CloseCollection();
    }

    [Fact]
    public async Task ResultText_UsesExactSpanishFormat()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());
        Assert.Equal("7 fotos", grid.ResultText);

        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa", IncludeSubfolders = true });
        Assert.Equal("3 de 7 fotos", grid.ResultText);
        services.CloseCollection();
    }

    [Fact]
    public async Task SelectAll_NotifiesSelectionOnce()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());
        int events = 0;
        grid.SelectionChanged += (_, _) => events++;

        grid.SelectAll();

        Assert.Equal(7, grid.Selection.Count);
        Assert.Equal(1, events);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetAsCover_ChangesEffectiveCoverAndTree_AndIsUndoable()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        await browser.Grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });

        var catalog = services.Session!.Db.Catalog;
        long folderId = catalog.GetFolder("1989.08.11 Playa")!.Id;
        long firstCover = catalog.GetEffectiveCover(folderId)!.Value;
        PhotoCell target = browser.Grid.Cells.First(cell => cell.PhotoId != firstCover);

        browser.Grid.Current = target;
        browser.Grid.SetAsCoverCommand.Execute(null);

        Assert.Equal(target.PhotoId, catalog.GetEffectiveCover(folderId));
        Assert.True(services.Session.Db.Undo.CanUndo);

        browser.Grid.ResetCoverCommand.Execute(null);
        Assert.Equal(firstCover, catalog.GetEffectiveCover(folderId));

        services.Session.Db.Undo.Undo();
        Assert.Equal(target.PhotoId, catalog.GetEffectiveCover(folderId));
        services.CloseCollection();
    }

    [Fact]
    public async Task CellSize_Debounce_SavesOnDispatcherThreadWithoutThrowing()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        // Quien reaccionaba al cambio de ajustes desde otro hilo era la ventana principal.
        var shell = new ShellViewModel(services);

        int dispatcherThread = 0;
        int settingsThread = 0;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            try
            {
                dispatcherThread = Environment.CurrentManagedThreadId;
                using var grid = new PhotoGridViewModel(services) { Dispatcher = dispatcher };
                services.SettingsChanged += (_, _) => settingsThread = Environment.CurrentManagedThreadId;

                // Varios cambios seguidos: el debounce solo guarda el último, en el hilo de interfaz.
                grid.CellSize = 120;
                grid.CellSize = 150;
                grid.CellSize = 300;

                bool saved = StaPump.PumpUntil(dispatcher,
                    () => Math.Abs(services.Settings.ThumbnailSize - 300) < 0.01,
                    TimeSpan.FromSeconds(5));
                Assert.True(saved, "el debounce no guardó el tamaño de la celda");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, TimeSpan.FromSeconds(20));

        Assert.Null(failure);
        Assert.Equal(300d, services.Settings.ThumbnailSize);
        Assert.Equal(dispatcherThread, settingsThread);
        Assert.Equal(Screen.Browser, shell.Current);
        services.CloseCollection();
    }

    [Fact]
    public async Task CellSize_WithoutDispatcher_SavesImmediately()
    {
        // Sin aplicación WPF (Dispatcher null) no hay hilo de interfaz que proteger: el seam guarda
        // el ajuste al momento en vez de esperar al debounce.
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using var grid = new PhotoGridViewModel(services) { Dispatcher = null };
        grid.CellSize = 220;

        Assert.Equal(220d, services.Settings.ThumbnailSize);
        services.CloseCollection();
    }
}
