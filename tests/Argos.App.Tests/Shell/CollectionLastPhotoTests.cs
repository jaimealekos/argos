using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Tarea 117: última foto vista por colección, guardada y reabierta sin escribir en la base.</summary>
public class CollectionLastPhotoTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ClosingWithASelectedPhotoSavesItAndReopeningNavigatesToItsFolder()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("A/1.jpg");
        collection.WriteJpeg("A/2.jpg");
        var services = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        Photo photo = services.Session!.Db.Catalog.GetPhotoByPath("A/2.jpg")!;
        services.CurrentPhotoProvider = () => photo.Id;
        await services.CloseCollectionAsync().WaitAsync(Timeout);

        CollectionEntry saved = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Equal(photo.RelPath, saved.LastPhotoRelPath);

        var reopened = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await reopened.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        BrowserNavigation? navigation = reopened.Navigation.TakePendingBrowser();

        Assert.NotNull(navigation);
        Assert.Equal(photo.Id, navigation!.SelectPhotoId);
        Assert.Equal("A", navigation.Filter.FolderRelPath);
        Assert.False(navigation.Filter.IncludeSubfolders);
        await reopened.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task TheViewerPhotoWinsOverTheSelectedPhotoInTheScreen()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("A/1.jpg");
        collection.WriteJpeg("A/2.jpg");
        var services = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        Photo screen = services.Session!.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        Photo viewer = services.Session!.Db.Catalog.GetPhotoByPath("A/2.jpg")!;
        services.CurrentPhotoProvider = () => screen.Id;
        services.SetViewerPhoto(viewer.Id);

        await services.CloseCollectionAsync().WaitAsync(Timeout);

        CollectionEntry saved = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Equal(viewer.RelPath, saved.LastPhotoRelPath);
    }

    [Fact]
    public async Task AMissingPhotoOrTheSettingOffDoesNotNavigate()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);

        var store = new AppSettingsStore(collection.SettingsPath);
        services.UpdateSettings(s => store.SetCollectionLastPhoto(s, collection.Root, "A/no-existe.jpg"));
        await services.CloseCollectionAsync().WaitAsync(Timeout);

        var reopened = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        await reopened.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        Assert.False(reopened.Navigation.HasPendingBrowser);
        await reopened.CloseCollectionAsync().WaitAsync(Timeout);

        // Con el ajuste apagado tampoco se guarda lo que se está mirando.
        var disabled = new AppServices(new AppSettingsStore(collection.SettingsPath), new FakeDialogService());
        disabled.UpdateSettings(s => s with { ReopenLastPhotoPerCollection = false });
        await disabled.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        Photo photo = disabled.Session!.Db.Catalog.GetPhotoByPath("A/1.jpg")!;
        disabled.CurrentPhotoProvider = () => photo.Id;
        await disabled.CloseCollectionAsync().WaitAsync(Timeout);

        CollectionEntry entry = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Equal("A/no-existe.jpg", entry.LastPhotoRelPath);
        Assert.False(disabled.Navigation.HasPendingBrowser);
    }

    [Fact]
    public async Task ItWorksWithACollectionForcedReadOnly()
    {
        using var collection = new TempCollection();
        collection.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(collection.Root))
            await new CollectionScanner(session).ScanAsync(null, TestContext.Current.CancellationToken);
        Photo photo;
        using (CollectionSession session = CollectionSession.Open(collection.Root))
            photo = session.Db.Catalog.GetPhotoByPath("A/1.jpg")!;

        var store = new AppSettingsStore(collection.SettingsPath);
        store.Save(new AppSettings
        {
            Collections =
            [
                new CollectionEntry(collection.Root, "Solo lectura", DateTime.UtcNow) { ReadOnly = true },
            ],
        });
        var services = new AppServices(store, new FakeDialogService());
        await services.OpenCollectionAsync(collection.Root).WaitAsync(Timeout);
        Assert.True(services.Session!.ReadOnly);

        services.ViewState.SetDivider("browser.treeWidth", 333);
        Assert.Equal(333, services.ViewState.GetDivider("browser.treeWidth"));
        services.CurrentPhotoProvider = () => photo.Id;
        await services.CloseCollectionAsync().WaitAsync(Timeout);

        CollectionEntry saved = new AppSettingsStore(collection.SettingsPath).Load().Collections.Single();
        Assert.Equal(333, saved.View!.Dividers["browser.treeWidth"]);
        Assert.Equal(photo.RelPath, saved.LastPhotoRelPath);
    }
}
