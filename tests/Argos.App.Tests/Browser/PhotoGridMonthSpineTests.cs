using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Lomo de mes y casilla «Meses» en la rejilla (docs/tareas.md, tarea 84; docs/DISENO.md §15.7):
/// solo con orden por fecha, sin mes cuando la fecha no lo conoce, y activable sin perder la
/// selección.
/// </summary>
public class PhotoGridMonthSpineTests
{
    [Fact]
    public async Task ApplyAsync_DateOrder_InterleavesMonthSpinesInsideEachYear()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        SetTaken(services, "1989.08.11 Playa/foto-2.jpg", "1989-01-15T10:00:00");
        SetTaken(services, "1989.08.11 Playa/foto-10.jpg", "1989-08-11T10:00:00");
        SetTaken(services, "1989.08.11 Playa/foto-1.jpg", "1989-12-01T10:00:00");

        using var grid = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        string[] sequence = grid.Items.Select(item => item switch
        {
            YearSpineCell year => $"Año {year.YearText}",
            MonthSpineCell month => $"Mes {month.MonthText}",
            PhotoCell photo => photo.FileName,
            _ => "?",
        }).ToArray();

        Assert.Equal(new[]
        {
            "Año 1989", "Mes 01.1989", "foto-2.jpg", "Mes 08.1989", "foto-10.jpg", "Mes 12.1989",
            "foto-1.jpg", "Año 1992", "Mes 02.1992", "nieve-1.jpg", "nieve-2.jpg",
            "Año Sin fecha", "caja-1.jpg", "caja-2.jpg",
        }, sequence);

        MonthSpineCell[] months = grid.Items.OfType<MonthSpineCell>().ToArray();
        Assert.Equal(new[] { "01.1989", "08.1989", "12.1989", "02.1992" }, months.Select(m => m.MonthText));
        Assert.Equal(new[] { 1, 1, 1, 2 }, months.Select(m => m.PhotoCount));
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowMonthSpines_Off_RemovesOnlyTheMonthSpinesAndKeepsTheSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using var grid = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        PhotoCell selected = grid.Cells[1];
        grid.SelectSingle(selected);
        Assert.Contains(grid.Items, item => item is MonthSpineCell);

        grid.ShowMonthSpines = false;
        await grid.WaitForMonthSpinesRefreshAsync();

        Assert.DoesNotContain(grid.Items, item => item is MonthSpineCell);
        Assert.Contains(grid.Items, item => item is YearSpineCell);
        Assert.Same(selected, grid.Current);
        Assert.Contains(selected, grid.Selection);

        grid.ShowMonthSpines = true;
        await grid.WaitForMonthSpinesRefreshAsync();
        Assert.Contains(grid.Items, item => item is MonthSpineCell);
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowMonthSpines_IsRememberedBetweenGridsAndOnByDefault()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using (var grid = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc })
        {
            Assert.True(grid.ShowMonthSpines);
            await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
            grid.ShowMonthSpines = false;
            await grid.WaitForMonthSpinesRefreshAsync();
        }

        using var reopened = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc };
        Assert.False(reopened.ShowMonthSpines);
        await reopened.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        Assert.DoesNotContain(reopened.Items, item => item is MonthSpineCell);
        services.CloseCollection();
    }

    [Theory]
    [InlineData(PhotoSort.FolderThenName)]
    [InlineData(PhotoSort.FolderThenNameDesc)]
    [InlineData(PhotoSort.RatingAsc)]
    [InlineData(PhotoSort.RatingDesc)]
    public async Task ApplyAsync_NotDateOrder_HasNoMonthSpines(PhotoSort sort)
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using var grid = new PhotoGridViewModel(services) { Sort = sort };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        Assert.DoesNotContain(grid.Items, item => item is MonthSpineCell);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_UnknownMonth_DoesNotGetAMonthSpine()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1989.00.00 Solo año/a.jpg");
        tmp.WriteJpeg("1989.00.00 Solo año/b.jpg");
        tmp.WriteJpeg("1989.05.10 Con mes/c.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using var grid = new PhotoGridViewModel(services) { Sort = PhotoSort.DateAsc };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        Assert.DoesNotContain(grid.Items, item => item is MonthSpineCell month && month.Month == 0);
        MonthSpineCell single = Assert.Single(grid.Items.OfType<MonthSpineCell>());
        Assert.Equal("05.1989", single.MonthText);
        Assert.Equal(1, single.PhotoCount);
        Assert.Equal(3, grid.Items.OfType<YearSpineCell>().Single().PhotoCount);
        services.CloseCollection();
    }

    /// <summary>Fija la fecha EXIF (ISO 8601) de una foto ya escaneada, para mezclar meses.</summary>
    private static void SetTaken(AppServices services, string relPath, string taken)
    {
        Photo photo = services.Session!.Db.Catalog.GetPhotoByPath(relPath)!;
        services.Session.Db.Catalog.UpdatePhotoFile(photo.Id, new PhotoFileInfo(
            photo.Size, photo.MtimeUtc, photo.ContentHash, photo.Width, photo.Height, photo.Orientation, taken));
    }
}
