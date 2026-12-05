using Argos.App.Shell;
using Argos.App.Timeline;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Línea temporal: elegir periodo carga sus fotos en la propia pantalla y el visor las abre.</summary>
public class TimelineNavigationTests
{
    [Fact]
    public async Task SelectYear_LoadsThePhotosInTheScreenWithoutNavigatingAway()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("1989.08.11 Playa/1.jpg");
        using (temp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();
            NavigationWiring.Attach(timeline, services.Navigation);

            await timeline.SelectYearAsync(1989);

            Assert.Single(timeline.Grid.Cells);
            Assert.False(services.Navigation.HasPendingBrowser);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SelectDecade_LoadsAllThePhotosOfTheDecade()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("1989.08.11 Playa/1.jpg");
        using (temp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();
            NavigationWiring.Attach(timeline, services.Navigation);

            await timeline.SelectDecadeAsync(timeline.DecadeLabels.Single().Decade);

            Assert.Single(timeline.Grid.Cells);
            Assert.False(services.Navigation.HasPendingBrowser);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SelectUndated_LoadsTheUndatedPhotosInTheScreen()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("Sin fecha/1.jpg");
        using (temp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();
            NavigationWiring.Attach(timeline, services.Navigation);

            await timeline.SelectUndatedAsync();

            Assert.Single(timeline.Grid.Cells);
            Assert.False(services.Navigation.HasPendingBrowser);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task OpenViewer_RequestsTheViewerWithThePeriodPhotos()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("1989.08.11 Playa/1.jpg");
        using (temp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();
            NavigationWiring.Attach(timeline, services.Navigation);
            await timeline.SelectYearAsync(1989);

            ViewerNavigation? opened = null;
            services.Navigation.ViewerRequested += (_, request) => opened = request;
            timeline.Grid.OpenViewerCommand.Execute(null);

            Assert.NotNull(opened);
            Assert.Single(opened!.PhotoIds);
            services.CloseCollection();
        }
    }
}
