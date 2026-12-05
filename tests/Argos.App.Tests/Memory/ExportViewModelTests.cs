using System.IO;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Memory;

public class ExportViewModelTests
{
    [Fact]
    public async Task JpegExport_TwoPhotosToTempFolder_WritesTwoFiles()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg", 60, 40);
        tmp.WriteJpeg("A/2.jpg", 50, 30);
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        string outDir = Path.Combine(Path.GetTempPath(), "argos-mem-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var vm = new ExportViewModel(services, ids, "Prueba")
            {
                Kind = ExportKind.Jpeg,
                Target = outDir,
            };

            await vm.ExportCommand.ExecuteAsync(null);

            Assert.True(Directory.Exists(outDir));
            Assert.Equal(2, Directory.GetFiles(outDir).Length);
            Assert.Empty(dialogs.Errors);
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task JpegExport_InsideCollectionOutsideArgos_ShowsErrorAndWritesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        string inside = Path.Combine(tmp.Root, "Exportes");
        var vm = new ExportViewModel(services, ids, "Prueba")
        {
            Kind = ExportKind.Jpeg,
            Target = inside,
        };

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.NotEmpty(dialogs.Errors);
        Assert.False(Directory.Exists(inside));
        services.CloseCollection();
    }

    [Fact]
    public async Task Cancel_DoesNotReportErrors()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        string outDir = Path.Combine(Path.GetTempPath(), "argos-mem-cancel-" + Guid.NewGuid().ToString("N"));
        try
        {
            var vm = new ExportViewModel(services, ids, "Prueba")
            {
                Kind = ExportKind.Jpeg,
                Target = outDir,
            };

            Task export = vm.ExportCommand.ExecuteAsync(null);
            vm.CancelCommand.Execute(null);
            await export;

            Assert.Empty(dialogs.Errors);
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
            services.CloseCollection();
        }
    }
    [Fact]
    public async Task ReadOnlyCollection_DoesNotOfferXmpAndRefusesToWriteIt()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var seed = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await seed.OpenCollectionAsync(tmp.Root);
        await seed.CloseCollectionAsync();

        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) { ReadOnly = true },
            },
        });
        await services.OpenCollectionAsync(tmp.Root);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        var vm = new ExportViewModel(services, ids, "Prueba");

        Assert.DoesNotContain(ExportKind.Xmp, vm.Kinds);

        vm.Kind = ExportKind.Xmp;
        await vm.ExportCommand.ExecuteAsync(null);

        Assert.NotEmpty(dialogs.Errors);
        Assert.False(Directory.Exists(services.Session.XmpDir));
        services.CloseCollection();
    }

}
