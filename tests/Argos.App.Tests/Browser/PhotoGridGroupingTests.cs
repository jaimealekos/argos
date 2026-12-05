using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Cabeceras de grupo por carpeta en la rejilla (docs/modulos/app-navegador.md, línea 106).</summary>
public class PhotoGridGroupingTests
{
    [Fact]
    public async Task ApplyAsync_SubfoldersInFolderThenName_MarksFirstCellOfEachFolder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        Assert.Equal("Playa", grid.Cells[0].GroupTitle);
        Assert.Contains("1989", grid.Cells[0].GroupSubtitle);
        Assert.Null(grid.Cells[1].GroupTitle);
        Assert.Null(grid.Cells[2].GroupTitle);
        Assert.Equal("Nieve", grid.Cells[3].GroupTitle);
        Assert.Contains("1992", grid.Cells[3].GroupSubtitle);
        Assert.Equal("ROL-010", grid.Cells[5].GroupTitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_OtherFlowSort_StillMarksTheFirstPhotoOfEachFolder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        grid.Sort = PhotoSort.DateDesc;
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        // El marbete va en la primera foto de cada carpeta también en «Fecha» (tarea 34, §14.3.2).
        Assert.True(grid.Cells[0].IsFolderStart);
        Assert.Equal(3, grid.Cells.Count(cell => cell.IsFolderStart));
        services.CloseCollection();
    }
}
