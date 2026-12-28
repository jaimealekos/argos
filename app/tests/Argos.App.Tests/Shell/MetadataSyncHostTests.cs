using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.Tests.Shell;

public class MetadataSyncHostTests
{
    [Fact]
    public async Task SavingMetadata_WritesThePhotosAndReportsProgressAndTheEnd()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var fake = new FakeMetadataExifTool();
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, fake);
        MetadataSyncHost host = services.Metadata!;
        var statuses = new List<MetadataStatus?>();
        host.StatusChanged += (_, status) =>
        {
            lock (statuses)
                statuses.Add(status);
        };

        long[] ids = services.Session!.Db.Catalog.GetPhotos()
            .OrderBy(photo => photo.Id).Take(3).Select(photo => photo.Id).ToArray();
        var viewModel = new EditMetadataViewModel(services, ids)
        {
            Mode = DateEditMode.Year,
            YearText = "1978",
        };

        Assert.True(await viewModel.SaveAsync());
        await host.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        Assert.All(ids, id => Assert.Equal("1978-01-01T00:00:00",
            services.Session.Db.Catalog.GetPhoto(id)!.Taken));
        Assert.Equal(0, MetadataTestSupport.DirtyCount(services.Session));
        Assert.Null(host.Status);

        lock (statuses)
        {
            Assert.Contains(statuses, status => status?.Text == "Guardando datos en las fotos… 0 de 3");
            Assert.Contains(statuses, status => status?.Progress == 1);
        }

        foreach (long id in ids)
        {
            string relative = services.Session.Db.Catalog.GetPhoto(id)!.RelPath;
            Assert.Contains(fake.Calls, args => args[^1] == tmp.PathOf(relative));
        }

        services.CloseCollection();
    }

    [Fact]
    public async Task EditingDuringAWrite_DoesNotCutTheWriteAndSavesBothEdits()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var fake = new FakeMetadataExifTool { HoldWrites = new TaskCompletionSource() };
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, fake);
        MetadataSyncHost host = services.Metadata!;
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        var first = new EditMetadataViewModel(services, new[] { ids[0] }) { Mode = DateEditMode.Year, YearText = "1978" };
        Assert.True(await first.SaveAsync());
        await fake.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var second = new EditMetadataViewModel(services, new[] { ids[1] }) { Mode = DateEditMode.Year, YearText = "1980" };
        Assert.True(await second.SaveAsync());
        fake.HoldWrites.SetResult();
        await host.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        Assert.False(fake.WriteCancelled);
        Assert.Equal(0, MetadataTestSupport.DirtyCount(services.Session));

        services.CloseCollection();
    }

    [Fact]
    public async Task WithoutExifTool_WarnsOnceAndLeavesTheDatePendingInTheCatalog()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, exifTool: null, disableDiscovery: true);
        MetadataSyncHost host = services.Metadata!;

        Assert.False(host.HasExifTool);
        Assert.Equal(MetadataSyncHost.MissingExifToolWarning, host.Warning);
        Assert.Equal(MetadataSyncHost.MissingExifToolWarning, host.Status!.Text);

        long id = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var viewModel = new EditMetadataViewModel(services, new[] { id })
        {
            Mode = DateEditMode.Year,
            YearText = "1978",
        };

        Assert.True(await viewModel.SaveAsync());
        await host.WaitForIdleAsync(TimeSpan.FromSeconds(2));

        Assert.Equal("1978-01-01T00:00:00", services.Session.Db.Catalog.GetPhoto(id)!.Taken);
        Assert.Equal(1, MetadataTestSupport.DirtyCount(services.Session));
        Assert.Equal(MetadataSyncHost.MissingExifToolWarning, host.Status!.Text);

        services.CloseCollection();
    }
}
