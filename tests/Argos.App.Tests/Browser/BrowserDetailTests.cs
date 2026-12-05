using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Ancho y visibilidad de la vista previa y del panel de datos (docs/DISENO.md §8.2.5, §8.2.6).</summary>
public class BrowserDetailTests
{
    [Fact]
    public async Task PreviewWidth_DefaultsAutoClampedAndPersisted()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        Assert.Equal(0, browser.PreviewWidth);

        browser.SavePreviewWidth(700);
        Assert.Equal(700, browser.PreviewWidth);
        browser.SavePreviewWidth(100);
        Assert.Equal(320, browser.PreviewWidth);
        browser.SavePreviewWidth(420);
        Assert.Equal(420, browser.PreviewWidth);
        browser.Dispose();

        var reloaded = new BrowserViewModel(services);
        Assert.Equal(420, reloaded.PreviewWidth);

        // Doble clic en el divisor: vuelve al reparto automático.
        reloaded.SetPreviewAuto();
        Assert.Equal(0, reloaded.PreviewWidth);
        reloaded.Dispose();

        var auto = new BrowserViewModel(services);
        Assert.Equal(0, auto.PreviewWidth);
        auto.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task PreviewOpen_DefaultsOpenAndPersistsClosed()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        Assert.True(browser.PreviewOpen);

        browser.PreviewOpen = false;
        Assert.False(browser.Preview.IsOpen);
        browser.Dispose();

        var reloaded = new BrowserViewModel(services);
        Assert.False(reloaded.PreviewOpen);
        reloaded.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task DataPanel_DefaultsClosedAndPersistsOpen()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        Assert.False(browser.Info.IsDataOpen);
        Assert.Equal(0, browser.Info.DataHeight);

        browser.Info.IsDataOpen = true;
        browser.Info.SaveDataHeight(240);
        browser.Dispose();

        var reloaded = new BrowserViewModel(services);
        Assert.True(reloaded.Info.IsDataOpen);
        Assert.Equal(240, reloaded.Info.DataHeight);
        reloaded.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task OldDetailWidthSetting_IsIgnored()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        services.TryWithDatabase(session => session.Db.Catalog.SetSetting("browser.detailWidth", "380"));

        var browser = new BrowserViewModel(services);
        Assert.Equal(0, browser.PreviewWidth);
        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task FolderNode_HasNote_ReflectsCatalogNote()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode playa = tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa");
        Assert.False(playa.HasNote);

        services.TryWithDatabase(session =>
        {
            Folder folder = session.Db.Catalog.GetFolder(playa.RelPath)!;
            session.Db.Catalog.SetFolderNote(folder.Id, "Playa de la familia");
            return true;
        });

        tree.Reload();
        Assert.True(tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa").HasNote);
        services.CloseCollection();
    }
}
