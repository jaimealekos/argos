using Argos.App.Memory;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Memory;

public class DuplicatesViewModelTests
{
    [Fact]
    public async Task TwoIdenticalCopies_ProduceOneGroupOfTwo()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);

        const long hash = 0x0123456789ABCDEFL;
        foreach (var photo in services.Session!.Db.Catalog.GetPhotos())
            services.Session.Db.Catalog.SetPHash(photo.Id, hash);

        var vm = new DuplicatesViewModel(services);
        await vm.LoadTask;

        DuplicateGroupItem group = Assert.Single(vm.Groups);
        Assert.Equal(2, group.Photos.Count);
        services.CloseCollection();
    }

    [Fact]
    public async Task ChangingSensitivity_ReloadsOnceAndStopsLoading()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);

        const long hash = 0x0123456789ABCDEFL;
        foreach (var photo in services.Session!.Db.Catalog.GetPhotos())
            services.Session.Db.Catalog.SetPHash(photo.Id, hash);

        var vm = new DuplicatesViewModel(services);
        await vm.LoadTask;

        vm.Sensitivity = 10;
        await vm.LoadTask;

        Assert.False(vm.IsLoading);
        Assert.Single(vm.Groups);
        Assert.Empty(dialogs.Errors);
        services.CloseCollection();
    }
}
