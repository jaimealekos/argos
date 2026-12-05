using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Globo con la fecha de la foto al dejar el cursor sobre una miniatura (tarea 29): la fecha
/// efectiva se carga por lotes con los atributos y respeta la precisión de la carpeta.
/// </summary>
public class PhotoCellDateToolTipTests
{
    [Fact]
    public async Task VisibleCells_GetTheEffectiveDateWithDayPrecision()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1989.08.11 Playa" }, includeSubfolders: false);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);

        Assert.NotEmpty(browser.Grid.Cells);
        Assert.All(browser.Grid.Cells, cell => Assert.Equal("11 de agosto de 1989", cell.DateText));

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task MonthPrecision_OmitsTheDayAndWithoutDate_LeavesNoToolTip()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1992.02.00 Nieve" }, includeSubfolders: false);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        Assert.All(browser.Grid.Cells, cell => Assert.Equal("febrero de 1992", cell.DateText));

        browser.Filter.SetFolders(new[] { "Caja 2/ROL-010" }, includeSubfolders: false);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        Assert.NotEmpty(browser.Grid.Cells);
        Assert.All(browser.Grid.Cells, cell => Assert.Null(cell.DateText));

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task LoadAttributes_WithoutSession_DiscardsTheBatchWithoutThrowing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);

        services.CloseCollection();

        // Sin sesión la lectura por lotes se descarta; antes, la tupla por valor no era null y
        // reventaba al aplicar un resumen nulo.
        await browser.Grid.LoadAttributesAsync(new[] { 1L });

        browser.Dispose();
    }
}
