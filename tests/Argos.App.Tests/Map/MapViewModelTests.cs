using Argos.App.Map;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Geo;
using Argos.Core.Metadata;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>ViewModel del mapa (tarea 68): índice, zona visible, grupo elegido, filtros y vacíos.</summary>
public class MapViewModelTests
{
    [Fact]
    public async Task LoadBuildsTheIndexAndShowsEveryLocatedPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        tmp.WriteJpeg("A/c.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 3);
            Location(services, ids[0], 40.00, -3.00);
            Location(services, ids[1], 40.01, -3.01);
            Location(services, ids[2], 40.02, -3.02);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();

            Assert.Equal(3, viewModel.Index!.Count);
            Assert.Equal(3, viewModel.LocatedCount);
            Assert.Equal(3, viewModel.PhotoCount);
            Assert.True(viewModel.HasLocations);
            Assert.False(viewModel.IsEmpty);

            var view = new MapViewport(900, 600);
            view.SetView(40.01, -3.01, 8);
            viewModel.OnViewportChanged(view);
            await viewModel.ShowVisiblePhotosAsync();

            Assert.Equal(3, viewModel.Grid.Cells.Count);
            Assert.Equal("Todas las fotos con ubicación", viewModel.HeaderTitle);
            Assert.Equal("3 de 3 fotos", viewModel.HeaderSubtitle);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task PreviewStartsClosedAndIsRememberedApartFromFolders()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            var first = new MapViewModel(services);
            Assert.False(first.Workspace.PreviewOpen);

            first.Workspace.PreviewOpen = true;
            var folders = new Argos.App.Browser.PhotoWorkspaceViewModel(services);
            folders.PreviewOpen = false;

            Assert.True(new MapViewModel(services).Workspace.PreviewOpen);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SelectingAGroupRestrictsTheGridAndClearingReturnsToTheZone()
    {
        using var tmp = new TempCollection();
        for (int index = 0; index < 4; index++)
            tmp.WriteJpeg($"Playa/{index}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 4);
            foreach (long id in ids.Take(3))
                Location(services, id, 40.0, -3.0);
            Location(services, ids[3], 41.0, -2.0);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();

            var view = new MapViewport(900, 600);
            view.SetView(40, -3, 9);
            viewModel.OnViewportChanged(view);

            GeoCluster group = viewModel.Index!.GetClusters(-180, -85, 180, 85, 9)
                .Single(cluster => cluster.Count == 3);
            await viewModel.SelectClusterAsync(group);

            Assert.Equal(group.ClusterId, viewModel.SelectedClusterId);
            Assert.Equal("En este punto", viewModel.HeaderTitle);
            Assert.Equal(3, viewModel.Grid.Cells.Count);
            Assert.Equal("Ver toda la zona", viewModel.HeaderLinkText);

            await viewModel.ClearClusterAsync();

            Assert.Null(viewModel.SelectedClusterId);
            Assert.Equal("En esta zona", viewModel.HeaderTitle);
            Assert.Null(viewModel.HeaderLinkText);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task FilterRebuildsTheIndexWithoutMovingTheMap()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        tmp.WriteJpeg("A/c.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 3);
            Location(services, ids[0], 40.0, -3.0);
            Location(services, ids[1], 41.0, -2.0);
            Location(services, ids[2], 42.0, -1.0);
            services.Session!.Db.Catalog.SetRating(new[] { ids[0] }, 5);
            services.Session.Db.Catalog.SetRating(new[] { ids[1] }, 2);
            services.Session.Db.Catalog.SetRating(new[] { ids[2] }, 1);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();
            Assert.Equal(3, viewModel.Index!.Count);

            viewModel.Filter.Apply(new PhotoFilter { MinRating = 5 });
            await viewModel.WaitForPendingAsync();

            Assert.Equal(1, viewModel.Index!.Count);
            Assert.Equal(1, viewModel.Grid.Cells.Count);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task CollectionWithoutLocationsShowsTheEmptyStateAfterReading()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            var viewModel = new MapViewModel(services)
            {
                GpsReadHook = (_, _) => Task.FromResult(0),
                GpsFinishDelay = TimeSpan.Zero,
            };

            await viewModel.ReloadAsync();
            await viewModel.WaitForGpsAsync();

            Assert.False(viewModel.HasLocations);
            Assert.True(viewModel.IsEmpty);
            Assert.Contains("Aquí saldrán", viewModel.Grid.EmptyMessage);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task GpsReadingPublishesProgressAndReloadsTheMarkers()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 2);
            var viewModel = new MapViewModel(services)
            {
                GpsFinishDelay = TimeSpan.Zero,
                GpsReadHook = async (progress, _) =>
                {
                    Location(services, ids[0], 40, -3);
                    Location(services, ids[1], 41, -2);
                    progress?.Report(new GpsProgress(1, 2));
                    progress?.Report(new GpsProgress(2, 2));
                    await Task.Yield();
                    return 2;
                },
            };

            string? finishedText = null;
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MapViewModel.GpsStatusText)
                    && viewModel.GpsStatusText is { } text)
                    finishedText = text;
            };

            await viewModel.ReloadAsync();
            await viewModel.WaitForGpsAsync();

            Assert.Equal(2, viewModel.Index!.Count);
            Assert.False(viewModel.IsReadingGps);
            Assert.Equal("Listo: 2 fotos con ubicación", finishedText);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task RestoringAfterTheViewerKeepsTheVisibleZoneMode()
    {
        using var tmp = new TempCollection();
        for (int index = 0; index < 4; index++)
            tmp.WriteJpeg($"Zona/{index}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 4);
            foreach (long id in ids.Take(3))
                Location(services, id, 40.0, -3.0);
            Location(services, ids[3], 41.0, -2.0);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();

            var view = new MapViewport(900, 600);
            view.SetView(40, -3, 9);
            viewModel.OnViewportChanged(view);
            await viewModel.ShowVisiblePhotosAsync();
            Assert.Equal(3, viewModel.Grid.Cells.Count);

            viewModel.Grid.SelectSingle(viewModel.Grid.Cells[0]);
            NavigationState state = viewModel.Capture();
            Assert.Null(state.MapClusterPhotoIds);
            Assert.Null(state.PhotoId);

            viewModel.Restore(state);
            await viewModel.WaitForPendingAsync();

            Assert.Null(viewModel.SelectedPhotoId);
            Assert.Equal("En esta zona", viewModel.HeaderTitle);
            Assert.Equal(3, viewModel.Grid.Cells.Count);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task FirstEntryOnlyPinsTheViewAfterAGestureOrRestore()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            foreach (long id in LocationIds(services, 2))
                Location(services, id, 40.0, -3.0);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();
            Assert.True(viewModel.NeedsFitAll);

            var view = new MapViewport(900, 600);
            view.SetView(41, -2, 8);
            viewModel.OnViewportChanged(view);
            Assert.True(viewModel.NeedsFitAll);

            await viewModel.OnViewportSettledAsync(view);
            Assert.False(viewModel.NeedsFitAll);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task FilterWithASelectedGroupClearsTheGroupWithoutThrowing()
    {
        using var tmp = new TempCollection();
        for (int index = 0; index < 4; index++)
            tmp.WriteJpeg($"Playa/{index}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            IReadOnlyList<long> ids = LocationIds(services, 4);
            foreach (long id in ids.Take(3))
                Location(services, id, 40.0, -3.0);
            Location(services, ids[3], 41.0, -2.0);
            services.Session!.Db.Catalog.SetRating(new[] { ids[3] }, 5);

            var viewModel = new MapViewModel(services);
            await viewModel.ReloadAsync();

            var view = new MapViewport(900, 600);
            view.SetView(40, -3, 9);
            viewModel.OnViewportChanged(view);

            GeoCluster group = viewModel.Index!.GetClusters(-180, -85, 180, 85, 9)
                .Single(cluster => cluster.Count == 3);
            await viewModel.SelectClusterAsync(group);
            Assert.NotNull(viewModel.SelectedClusterId);

            viewModel.Filter.Apply(new PhotoFilter { MinRating = 5 });
            await viewModel.WaitForPendingAsync();

            Assert.Null(viewModel.SelectedClusterId);
            Assert.Null(viewModel.SelectedPhotoId);
            Assert.Null(viewModel.HeaderLinkText);
            Assert.Equal(1, viewModel.Index!.Count);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task DisposeCancelsTheGpsReading()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var viewModel = new MapViewModel(services)
            {
                GpsFinishDelay = TimeSpan.Zero,
                GpsReadHook = async (_, ct) =>
                {
                    started.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled.TrySetResult();
                        throw;
                    }

                    return 0;
                },
            };

            await viewModel.ReloadAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(viewModel.IsReadingGps);

            viewModel.Dispose();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await viewModel.WaitForGpsAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(viewModel.IsReadingGps);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static IReadOnlyList<long> LocationIds(AppServices services, int count) =>
        services.Session!.Db.Catalog.GetPhotos().Take(count).Select(photo => photo.Id).ToArray();

    private static void Location(AppServices services, long photoId, double lat, double lon) =>
        services.Session!.Db.Catalog.SetLocation(photoId, lat, lon);
}
