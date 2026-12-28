using System.IO;
using System.Windows.Media.Imaging;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class HomeOrderingTests
{
    [Theory]
    [InlineData(0, 2, false, 1)]
    [InlineData(0, 2, true, 2)]
    [InlineData(2, 0, false, 0)]
    [InlineData(2, 0, true, 1)]
    [InlineData(1, 1, false, 1)]
    [InlineData(1, 1, true, 1)]
    public void DropIndex_TakesTheFinalPositionOnBothSides(
        int from, int targetIndex, bool after, int expected)
    {
        Assert.Equal(expected, HomeView.DropIndex(from, targetIndex, after));
    }

    [Fact]
    public void MoveCollectionCommand_WithAnUnregisteredPath_LeavesTheCardsAsTheyAre()
    {
        using var tmp = new TempCollection();
        string a = ExistingFolder(tmp, "AlbumA");
        string b = ExistingFolder(tmp, "AlbumB");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(a, "AlbumA", DateTime.UtcNow),
                new CollectionEntry(b, "AlbumB", DateTime.UtcNow),
            },
        });

        var home = new HomeViewModel(services);
        var unknown = new CollectionCard(Path.Combine(tmp.Root, "Otra"), "Otra", null,
            Array.Empty<BitmapSource>(), true, null);

        home.MoveCollectionCommand.Execute((unknown, 0));

        Assert.Equal(new[] { a, b }, home.Cards.Select(card => card.Path));
        Assert.Equal(new[] { a, b }, services.Settings.Collections.Select(entry => entry.Path));
    }

    [Fact]
    public async Task OpeningACollection_LeavesOrderingMode()
    {
        using var tmp = new TempCollection();
        string a = ExistingFolder(tmp, "AlbumA");
        tmp.WriteJpeg("AlbumA/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(a, "AlbumA", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services) { IsOrdering = true };
        await home.OpenCommand.ExecuteAsync(home.Cards.Single());

        Assert.False(home.IsOrdering);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task AddingACollection_LeavesOrderingMode()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("AlbumA/1.jpg");
        var dialogs = new FakeDialogService { FolderToReturn = tmp.PathOf("AlbumA") };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var home = new HomeViewModel(services) { IsOrdering = true };

        await home.AddCommand.ExecuteAsync(null);

        Assert.False(home.IsOrdering);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public void MoveCollectionCommand_ReordersCardsAndPersistsTheOrder()
    {
        using var tmp = new TempCollection();
        string a = ExistingFolder(tmp, "AlbumA");
        string b = ExistingFolder(tmp, "AlbumB");
        string c = ExistingFolder(tmp, "AlbumC");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(a, "AlbumA", DateTime.UtcNow),
                new CollectionEntry(b, "AlbumB", DateTime.UtcNow),
                new CollectionEntry(c, "AlbumC", DateTime.UtcNow),
            },
        });

        var home = new HomeViewModel(services);

        home.MoveCollectionCommand.Execute((home.Cards[2], 0));

        Assert.Equal(new[] { c, a, b }, home.Cards.Select(card => card.Path));
        var reloaded = new AppSettingsStore(tmp.SettingsPath).Load();
        Assert.Equal(new[] { c, a, b }, reloaded.Collections.Select(entry => entry.Path));
    }

    [Fact]
    public async Task OpeningACollection_KeepsTheManualOrder()
    {
        using var tmp = new TempCollection();
        string a = ExistingFolder(tmp, "AlbumA");
        string b = ExistingFolder(tmp, "AlbumB");
        tmp.WriteJpeg("AlbumA/1.jpg");
        tmp.WriteJpeg("AlbumB/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(a, "AlbumA", DateTime.UtcNow),
                new CollectionEntry(b, "AlbumB", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            },
        });

        await services.OpenCollectionAsync(b);
        await services.CloseCollectionAsync();

        Assert.Equal(new[] { a, b }, services.Settings.Collections.Select(entry => entry.Path));
    }

    private static string ExistingFolder(TempCollection tmp, string name)
    {
        string path = tmp.PathOf(name);
        Directory.CreateDirectory(path);
        return path;
    }
}
