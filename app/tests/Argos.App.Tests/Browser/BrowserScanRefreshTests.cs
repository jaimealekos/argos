using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Scanning;
using Xunit;

namespace Argos.App.Tests.Browser;

public class BrowserScanRefreshTests
{
    [Fact]
    public async Task ScanProgressRefreshesTreeAndEmptyGrid()
    {
        using var tmp = new TempCollection();
        var services = await BrowserTestSupport.OpenAsync(tmp);
        using var browser = new BrowserViewModel(services);

        Assert.True(browser.Grid.IsEmpty);
        Assert.Equal(0, browser.Tree.Root.PhotoCount);

        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        await new CollectionScanner(services.Session!).ScanAsync(null, CancellationToken.None);

        // Con el escaneo avanzando y la rejilla vacía, el navegador recarga árbol y rejilla.
        services.SetScanProgressForTest(new ScanProgress(2, 2, null));
        await browser.WaitForScanRefreshAsync();

        Assert.Equal(2, browser.Tree.Root.PhotoCount);
        Assert.Equal(2, browser.Grid.Cells.Count);

        // Al terminar el escaneo, una última recarga deja todo al día.
        services.SetScanProgressForTest(null);
        await browser.WaitForScanRefreshAsync();

        Assert.Equal(2, browser.Tree.Root.PhotoCount);
        Assert.Equal(2, browser.Grid.Cells.Count);

        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task ScanProgressWithinThreeSecondsDoesNotReloadAgain()
    {
        using var tmp = new TempCollection();
        var services = await BrowserTestSupport.OpenAsync(tmp);
        using var browser = new BrowserViewModel(services);

        tmp.WriteJpeg("A/1.jpg");
        await new CollectionScanner(services.Session!).ScanAsync(null, CancellationToken.None);
        services.SetScanProgressForTest(new ScanProgress(1, 1, null));
        await browser.WaitForScanRefreshAsync();
        Assert.Equal(1, browser.Tree.Root.PhotoCount);

        // Un segundo avance dentro del intervalo no vuelve a recargar el árbol.
        tmp.WriteJpeg("A/2.jpg");
        await new CollectionScanner(services.Session!).ScanAsync(null, CancellationToken.None);
        services.SetScanProgressForTest(new ScanProgress(2, 2, null));
        await browser.WaitForScanRefreshAsync();

        Assert.Equal(1, browser.Tree.Root.PhotoCount);

        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task ScanChangesAfterDisposeDoNotReload()
    {
        using var tmp = new TempCollection();
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);

        browser.Dispose();
        tmp.WriteJpeg("A/1.jpg");
        await new CollectionScanner(services.Session!).ScanAsync(null, CancellationToken.None);
        services.SetScanProgressForTest(null);
        await browser.WaitForScanRefreshAsync();

        Assert.Equal(0, browser.Tree.Root.PhotoCount);

        await services.CloseCollectionAsync();
    }
}
