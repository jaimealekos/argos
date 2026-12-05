using Argos.App.Map;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>El mapa rehace su índice cuando cambian las coordenadas de una foto (tarea 81).</summary>
public class MapPhotosChangedTests
{
    [Fact]
    public async Task PhotosChanged_WithANewLocation_AddsThePhotoToTheIndex()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        tmp.WriteJpeg("A/b.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
            services.Session.Db.Catalog.SetLocation(ids[0], 40.0, -3.0);

            using var map = new MapViewModel(services)
            {
                GpsReadHook = (_, _) => Task.FromResult(0),
            };
            await map.ReloadAsync();
            Assert.Equal(1, map.LocatedCount);

            services.Session.Db.Catalog.SetLocation(ids[1], 41.0, -2.0);
            services.RaisePhotosChanged(new[] { ids[1] });
            await map.WaitForPendingAsync();

            Assert.Equal(2, map.LocatedCount);
            Assert.Equal(2, map.Index!.Count);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task PhotosChanged_WithoutLocation_RemovesThePhotoFromTheIndex()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/a.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            long id = services.Session!.Db.Catalog.GetPhotos().Single().Id;
            services.Session.Db.Catalog.SetLocation(id, 40.0, -3.0);

            using var map = new MapViewModel(services)
            {
                GpsReadHook = (_, _) => Task.FromResult(0),
            };
            await map.ReloadAsync();
            Assert.Equal(1, map.LocatedCount);

            services.Session.Db.Catalog.ClearMetadata(new[] { id }, date: false, location: true, rating: false);
            services.RaisePhotosChanged(new[] { id });
            await map.WaitForPendingAsync();

            Assert.Equal(0, map.LocatedCount);
            Assert.Equal(0, map.Index!.Count);
        }
        finally
        {
            services.CloseCollection();
        }
    }
}
