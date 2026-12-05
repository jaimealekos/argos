using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Tarea 117: divisores recordados por colección con el ajuste encendido o apagado.</summary>
public class CollectionViewStateTests
{
    [Fact]
    public async Task WithTheSettingOnEachCollectionKeepsItsOwnDivider()
    {
        using var collectionA = new TempCollection();
        using var collectionB = new TempCollection();
        collectionA.WriteJpeg("1.jpg");
        collectionB.WriteJpeg("1.jpg");
        var services = new AppServices(new AppSettingsStore(collectionA.SettingsPath), new FakeDialogService());

        await services.OpenCollectionAsync(collectionA.Root);
        services.ViewState.SetDivider("browser.treeWidth", 300);
        Assert.Equal(300, services.ViewState.GetDivider("browser.treeWidth"));
        await services.CloseCollectionAsync();

        await services.OpenCollectionAsync(collectionB.Root);
        Assert.Null(services.ViewState.GetDivider("browser.treeWidth"));
        services.ViewState.SetDivider("browser.treeWidth", 400);
        Assert.Equal(400, services.ViewState.GetDivider("browser.treeWidth"));
        await services.CloseCollectionAsync();

        var store = new AppSettingsStore(collectionA.SettingsPath);
        AppSettings settings = store.Load();
        Assert.Equal(300, store.FindCollection(settings, collectionA.Root)!.View!.Dividers["browser.treeWidth"]);
        Assert.Equal(400, store.FindCollection(settings, collectionB.Root)!.View!.Dividers["browser.treeWidth"]);
    }

    [Fact]
    public async Task WithTheSettingOffItReturnsNullAndWritesNothing()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("1.jpg");
        var services = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root);

        services.UpdateSettings(s => s with { RememberLayoutPerCollection = false });
        Assert.Null(services.ViewState.GetDivider("browser.treeWidth"));

        services.ViewState.SetDivider("browser.treeWidth", 333);
        Assert.Null(services.ViewState.GetDivider("browser.treeWidth"));
        await services.CloseCollectionAsync();

        CollectionEntry entry = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Null(entry.View);
    }

    [Fact]
    public async Task ItUsesACatalogValueFromOlderVersionsAndSavesItInTheSettingsOnTheNextChange()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("1.jpg");
        var services = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root);

        services.TryWithDatabase(session => session.Db.Catalog.SetSetting("browser.treeWidth", "345"));
        Assert.Equal(345, services.ViewState.GetDivider("browser.treeWidth"));

        services.ViewState.SetDivider("browser.treeWidth", 360);
        await services.CloseCollectionAsync();

        CollectionEntry entry = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Equal(360, entry.View!.Dividers["browser.treeWidth"]);
    }
}
