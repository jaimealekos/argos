using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.App.Tests.People;
using Argos.App.Timeline;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Timeline;

/// <summary>La línea temporal relee sus años y el periodo al cambiar la fecha de una foto (tarea 81).</summary>
public class TimelinePhotosChangedTests
{
    [Fact]
    public async Task PhotosChanged_MovesThePhotoToItsNewYear()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var timeline = new TimelineViewModel(services);
        await timeline.ReloadAsync();
        Assert.DoesNotContain(timeline.Years, year => year.Year == 1990 && year.Count > 0);

        long id = catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
        catalog.SetTaken(new[] { id }, "1990-05-05T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await timeline.WaitForPeriodAsync();

        Assert.Equal(1, timeline.Years.Single(year => year.Year == 1990).Count);
        Assert.Equal(1, timeline.Years.Single(year => year.Year == 1988).Count);
        services.CloseCollection();
    }
    [Fact]
    public async Task HiddenTimeline_DoesNotReloadUntilItIsShownAgain()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var timeline = new TimelineViewModel(services);
        await timeline.ReloadAsync();
        timeline.SetActive(false);

        long id = catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
        catalog.SetTaken(new[] { id }, "1990-05-05T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await Task.Delay(250);

        Assert.DoesNotContain(timeline.Years, year => year.Year == 1990 && year.Count > 0);

        timeline.SetActive(true);
        await timeline.WaitForPeriodAsync();

        Assert.Equal(1, timeline.Years.Single(year => year.Year == 1990).Count);
        services.CloseCollection();
    }

    [Fact]
    public async Task PhotosChanged_DoesNotReloadTheGridTwice()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        var timeline = new TimelineViewModel(services);
        await timeline.ReloadAsync();

        int gridReloads = 0;
        timeline.Grid.DelayHook = _ =>
        {
            Interlocked.Increment(ref gridReloads);
            return Task.CompletedTask;
        };

        long id = catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
        catalog.SetTaken(new[] { id }, "1990-05-05T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await timeline.WaitForPeriodAsync();
        await timeline.Grid.WaitForPhotosReorderAsync();

        Assert.Equal(1, gridReloads);
        services.CloseCollection();
    }

    [Fact]
    public async Task PhotosChanged_WithoutDate_MovesThePhotoToUndated()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;
        catalog.SetTaken(new[] { id }, "1988-06-06T00:00:00");

        var timeline = new TimelineViewModel(services);
        await timeline.ReloadAsync();
        int undatedBefore = timeline.Undated;
        Assert.Equal(1, timeline.Years.Single(year => year.Year == 1988).Count);

        catalog.ClearMetadata(new[] { id }, date: true, location: false, rating: false);
        services.RaisePhotosChanged(new[] { id });
        await timeline.WaitForPeriodAsync();

        Assert.DoesNotContain(timeline.Years, year => year.Year == 1988 && year.Count > 0);
        Assert.Equal(undatedBefore + 1, timeline.Undated);
        services.CloseCollection();
    }
}
