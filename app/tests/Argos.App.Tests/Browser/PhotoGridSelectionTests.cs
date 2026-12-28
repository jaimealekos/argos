using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Selección y foco de la rejilla tal y como los dispara la vista: clic, Ctrl+clic, Mayús+clic,
/// Intro (abrir el visor con la actual) y la recarga que no debe perder el foco.
/// </summary>
public class PhotoGridSelectionTests
{
    [Fact]
    public async Task SelectSingle_MakesClickedCellTheCurrentAndOnlySelected()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell clicked = grid.Cells[3];
        grid.SelectSingle(clicked);

        Assert.Same(clicked, grid.Current);
        Assert.True(clicked.IsSelected);
        Assert.Equal(new[] { clicked.PhotoId }, grid.EffectiveIds());
        Assert.All(grid.Cells, cell => Assert.Equal(cell == clicked, cell.IsSelected));
        services.CloseCollection();
    }

    [Fact]
    public async Task ViewerSequence_WithSingleSelection_UsesAllCellsSoArrowsMove()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell clicked = grid.Cells[3];
        grid.SelectSingle(clicked);
        (IReadOnlyList<long> ids, int index) = grid.ViewerSequence(clicked.PhotoId);

        Assert.Equal(grid.Cells.Select(cell => cell.PhotoId).ToArray(), ids);
        Assert.Equal(3, index);
        services.CloseCollection();
    }

    [Fact]
    public async Task ViewerSequence_WithSeveralSelected_UsesSelectionAndCurrentPosition()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        grid.SelectSingle(grid.Cells[1]);
        grid.ExtendSelection(grid.Cells[4]);
        (IReadOnlyList<long> ids, int index) = grid.ViewerSequence(grid.Cells[4].PhotoId);

        Assert.Equal(grid.Cells.Skip(1).Take(4).Select(cell => cell.PhotoId).ToArray(), ids);
        Assert.Equal(3, index);
        services.CloseCollection();
    }

    [Fact]
    public async Task ToggleSelection_WithControl_AddsThenRemovesAndKeepsCurrent()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell first = grid.Cells[0];
        PhotoCell toggled = grid.Cells[2];
        grid.SelectSingle(first);

        grid.ToggleSelection(toggled);
        Assert.Equal(2, grid.Selection.Count);
        Assert.Contains(first, grid.Selection);
        Assert.Contains(toggled, grid.Selection);
        Assert.Same(toggled, grid.Current);

        grid.ToggleSelection(toggled);
        Assert.Single(grid.Selection);
        Assert.Contains(first, grid.Selection);
        Assert.False(toggled.IsSelected);
        services.CloseCollection();
    }

    [Fact]
    public async Task ExtendSelection_WithShift_SelectsRangeFromCurrent()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        grid.SelectSingle(grid.Cells[1]);
        grid.ExtendSelection(grid.Cells[4]);

        PhotoCell[] expected = grid.Cells.Skip(1).Take(4).ToArray();
        Assert.Equal(expected.Select(cell => cell.PhotoId).ToArray(), grid.EffectiveIds());
        Assert.All(expected, cell => Assert.True(cell.IsSelected));
        Assert.Same(grid.Cells[4], grid.Current);
        services.CloseCollection();
    }

    [Fact]
    public async Task OpenViewerCommand_OpensTheCurrentCell()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell target = grid.Cells[4];
        grid.SelectSingle(target);

        PhotoCell? atOpen = null;
        int opened = 0;
        grid.OpenViewerRequested += (_, _) =>
        {
            opened++;
            atOpen = grid.Current;
        };

        Assert.True(grid.OpenViewerCommand.CanExecute(null));
        grid.OpenViewerCommand.Execute(null);

        Assert.Equal(1, opened);
        Assert.Same(target, atOpen);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_Reload_KeepsCurrentWhenItIsStillPresent()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell chosen = grid.Cells[3];
        grid.SelectSingle(chosen);
        Assert.NotEqual(grid.Cells[0].PhotoId, grid.Current!.PhotoId);

        await grid.ApplyAsync(new PhotoFilter());

        Assert.NotNull(grid.Current);
        Assert.Equal(chosen.PhotoId, grid.Current!.PhotoId);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_Reload_WhenCurrentIsGone_FallsBackToFirstCell()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });
        grid.SelectSingle(grid.Cells[0]);

        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1992.02.00 Nieve" });

        Assert.NotNull(grid.Current);
        Assert.Equal(grid.Cells[0].PhotoId, grid.Current!.PhotoId);
        services.CloseCollection();
    }
}
