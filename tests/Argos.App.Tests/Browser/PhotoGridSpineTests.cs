using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Search;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Lomo de año y marbete de carpeta en la rejilla (docs/tareas.md, tarea 34; docs/DISENO.md §14.3):
/// la secuencia con lomos, el teclado que los salta y una selección que nunca los incluye.
/// </summary>
public class PhotoGridSpineTests
{
    [Fact]
    public async Task ApplyAsync_WholeCollection_PlacesASpineBeforeTheFirstPhotoOfEachYear()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        grid.Sort = PhotoSort.DateAsc;
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        string[] spines = grid.Items.OfType<YearSpineCell>().Select(spine => spine.YearText).ToArray();
        Assert.Equal(new[] { "1989", "1992", "Sin fecha" }, spines);
        // Cada lomo va justo antes de la primera foto de su año; el de mes, después del de año.
        Assert.IsType<YearSpineCell>(grid.Items[0]);
        Assert.Equal("08.1989", Assert.IsType<MonthSpineCell>(grid.Items[1]).MonthText);
        Assert.IsType<PhotoCell>(grid.Items[2]);
        Assert.Equal("1989", ((YearSpineCell)grid.Items[0]).YearText);
        // Coincidencia: la primera foto de «Playa» abre también su año; salen lomo y marbete.
        Assert.True(grid.Cells[0].IsFolderStart);
        Assert.Equal("Playa", grid.Cells[0].GroupTitle);
        Assert.Equal(3, grid.Cells[0].FolderCount);
        services.CloseCollection();
    }

    [Theory]
    [InlineData(96, 20, false, false, false)]
    [InlineData(160, 24, true, false, false)]
    [InlineData(200, 24, true, false, true)]
    [InlineData(256, 28, true, true, true)]
    public async Task CellSize_SetsTheMarbeteMetricsOfTheStep(
        double cellSize, double height, bool glyph, bool large, bool counter)
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        using var grid = new PhotoGridViewModel(services) { CellSize = cellSize };

        Assert.Equal(height, grid.LabelHeight);
        Assert.Equal(glyph, grid.LabelHasGlyph);
        Assert.Equal(large, grid.LabelIsLarge);
        Assert.Equal(counter, grid.LabelHasCounter);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_YearChangeInsideAFolder_AddsASpineAtEachChange()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        SetTaken(services, "1989.08.11 Playa/foto-10.jpg", "1990-05-01T10:00:00");

        var grid = new PhotoGridViewModel(services);
        grid.Sort = PhotoSort.DateAsc;
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa", IncludeSubfolders = true });

        int[] spineIndexes = grid.Items
            .Select((item, index) => (item, index))
            .Where(entry => entry.item is YearSpineCell)
            .Select(entry => entry.index)
            .ToArray();
        Assert.Equal(new[] { 0, 4 }, spineIndexes);
        Assert.Equal("1989", ((YearSpineCell)grid.Items[0]).YearText);
        Assert.Equal("08.1989", ((MonthSpineCell)grid.Items[1]).MonthText);
        Assert.Equal("1990", ((YearSpineCell)grid.Items[4]).YearText);
        Assert.Equal("05.1990", ((MonthSpineCell)grid.Items[5]).MonthText);
        Assert.Equal("foto-10.jpg", ((PhotoCell)grid.Items[6]).FileName);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_UndatedPhotos_GetTheSinFechaLomo()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        // El lomo apila «s.» y «f.»; el globo y el lector dicen «Sin fecha» entero (§15.3.3).
        using var grid = new PhotoGridViewModel(services) { CellSize = 96 };
        grid.Sort = PhotoSort.DateAsc;
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "Caja 2/ROL-010", IncludeSubfolders = true });

        var spine = Assert.IsType<YearSpineCell>(grid.Items[0]);
        Assert.Equal("Sin fecha", spine.YearText);
        Assert.Equal("s.\nf.", spine.StackedText);
        Assert.True(spine.IsUndated);
        Assert.Equal("Fotos sin fecha", spine.SpineAutomationName);
        Assert.Equal(2, spine.PhotoCount);
        Assert.Contains("2 fotos en esta vista", spine.SpineToolTip);
        Assert.Equal(12, spine.YearFontSize);
        Assert.Equal(80, spine.SpineHeight);

        grid.CellSize = 200;
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "Caja 2/ROL-010", IncludeSubfolders = true });
        Assert.Equal("Sin fecha", Assert.IsType<YearSpineCell>(grid.Items[0]).YearText);
        services.CloseCollection();
    }

    [Fact]
    public async Task ApplyAsync_RelevanceOrder_HasNoSpinesNorFolderLabels()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        ContentHit[] hits = grid.Cells.Select(cell => new ContentHit(cell.PhotoId, 1f)).ToArray();

        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true }, hits);

        Assert.DoesNotContain(grid.Items, item => item is YearSpineCell);
        Assert.All(grid.Cells, cell => Assert.Null(cell.GroupTitle));
        Assert.All(grid.Cells, cell => Assert.False(cell.IsFolderStart));
        services.CloseCollection();
    }

    [Theory]
    [InlineData(PhotoSort.FolderThenName)]
    [InlineData(PhotoSort.FolderThenNameDesc)]
    [InlineData(PhotoSort.RatingAsc)]
    [InlineData(PhotoSort.RatingDesc)]
    public async Task ApplyAsync_NameOrRatingOrder_WithInterleavedDates_HasNoSpines(PhotoSort sort)
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        // En orden natural dentro de la carpeta queda 1989, 1990, 1989: el mismo año se repetiría.
        SetTaken(services, "1989.08.11 Playa/foto-10.jpg", "1990-05-01T10:00:00");

        var grid = new PhotoGridViewModel(services) { Sort = sort };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        Assert.DoesNotContain(grid.Items, item => item is YearSpineCell);
        // El marbete de carpeta es independiente del lomo y sigue saliendo.
        Assert.Contains(grid.Cells, cell => cell.IsFolderStart);
        services.CloseCollection();
    }

    [Theory]
    [InlineData(PhotoSort.DateAsc, new[] { "1989", "1992", "Sin fecha" })]
    [InlineData(PhotoSort.DateDesc, new[] { "1992", "1989", "Sin fecha" })]
    public async Task ApplyAsync_DateOrder_PutsOneSpinePerYear(PhotoSort sort, string[] expected)
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services) { Sort = sort };
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        string[] spines = grid.Items.OfType<YearSpineCell>().Select(spine => spine.YearText).ToArray();
        Assert.Equal(expected, spines);
        Assert.Equal(spines.Length, spines.Distinct().Count());
        services.CloseCollection();
    }

    [Fact]
    public async Task SortChange_RecalculatesSpines()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        Assert.DoesNotContain(grid.Items, item => item is YearSpineCell);

        grid.Sort = PhotoSort.DateAsc;
        await grid.WaitForSortRefreshAsync();
        Assert.Equal(3, grid.Items.OfType<YearSpineCell>().Count());

        grid.Sort = PhotoSort.FolderThenName;
        await grid.WaitForSortRefreshAsync();
        Assert.DoesNotContain(grid.Items, item => item is YearSpineCell);
        services.CloseCollection();
    }

    [Fact]
    public async Task MoveCurrent_SkipsTheSpineBetweenYears()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        grid.Sort = PhotoSort.DateAsc;
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });

        grid.SelectSingle(grid.Cells[2]);
        Assert.IsType<PhotoCell>(grid.Items[4]);
        Assert.IsType<YearSpineCell>(grid.Items[5]);
        grid.MoveCurrent(1, extend: false);

        Assert.IsType<PhotoCell>(grid.Current);
        Assert.Equal("nieve-1.jpg", grid.Current!.FileName);

        grid.MoveCurrent(-1, extend: false);
        Assert.Equal("foto-10.jpg", grid.Current!.FileName);
        services.CloseCollection();
    }

    [Fact]
    public async Task SelectAll_NeverSelectsASpine()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        grid.Sort = PhotoSort.DateAsc;
        await grid.ApplyAsync(new PhotoFilter { IncludeSubfolders = true });
        Assert.Contains(grid.Items, item => item is YearSpineCell);

        grid.SelectAll();

        Assert.Equal(grid.Cells.Count, grid.Selection.Count);
        Assert.All(grid.Selection, cell => Assert.IsType<PhotoCell>(cell));
        Assert.Equal(grid.Cells.Count, grid.EffectiveIds().Count);
        services.CloseCollection();
    }

    /// <summary>Fija la fecha EXIF (ISO 8601) de una foto ya escaneada, para probar el cambio de año.</summary>
    private static void SetTaken(AppServices services, string relPath, string taken)
    {
        Photo photo = services.Session!.Db.Catalog.GetPhotoByPath(relPath)!;
        services.Session.Db.Catalog.UpdatePhotoFile(photo.Id, new PhotoFileInfo(
            photo.Size, photo.MtimeUtc, photo.ContentHash, photo.Width, photo.Height, photo.Orientation, taken));
    }
}
