using Argos.App.Browser;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

public class InfoPanelViewModelTests
{
    [Fact]
    public async Task Show_TwoPhotosWithDifferentRatings_MixedAndSetAffectsBoth()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1989.08.11 Playa/foto-1.jpg");
        tmp.WriteJpeg("1989.08.11 Playa/foto-2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var catalog = services.Session!.Db.Catalog;
        long folderId = catalog.GetFolder("1989.08.11 Playa")!.Id;
        var photos = catalog.GetPhotosInFolder(folderId, recursive: false)
            .OrderBy(photo => photo.FileName, StringComparer.Ordinal).ToList();
        catalog.SetRating(new[] { photos[0].Id }, 2);
        catalog.SetRating(new[] { photos[1].Id }, 4);

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { photos[0].Id, photos[1].Id });

        Assert.True(panel.HasMixedRating);
        Assert.Equal(-1, panel.Rating);

        panel.SetRating(4);

        Assert.False(panel.HasMixedRating);
        Assert.Equal(4, panel.Rating);
        Assert.Equal(4, catalog.GetPhoto(photos[0].Id)!.Rating);
        Assert.Equal(4, catalog.GetPhoto(photos[1].Id)!.Rating);
        services.CloseCollection();
    }

    [Fact]
    public async Task Show_SinglePhoto_ExposesFileNameAndDimensions()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg", width: 40, height: 30);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        long id = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { id });

        Assert.Equal("1.jpg", panel.FileName);
        Assert.Equal("40 × 30", panel.DimensionsText);
        Assert.Equal("1.jpg", panel.TitleText);
        services.CloseCollection();
    }
}
