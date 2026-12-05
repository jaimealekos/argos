using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Con la colección en solo lectura, el navegador no debe permitir ninguna edición.</summary>
public class ReadOnlyBrowserTests
{
    [Fact]
    public async Task Grid_ReadOnly_DisablesTaggingCoverAndRotation()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);
        Assert.True(services.Session!.ReadOnly);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());
        grid.SelectAll();

        Assert.False(grid.SetRatingOnSelection(3));
        Assert.False(grid.SetPickOnSelection(Pick.Accepted));
        Assert.False(grid.SetColorOnSelection(ColorLabel.Red));
        Assert.False(grid.SetAsCoverCommand.CanExecute(null));
        Assert.False(grid.RotateLeftCommand.CanExecute(null));
        Assert.All(grid.Cells, cell => Assert.Equal(0, cell.Rating));

        services.CloseCollection();
    }

    [Fact]
    public async Task InfoPanel_ReadOnly_DoesNotEditRatingNoteOrPlace()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);

        var catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { id });
        Assert.True(panel.IsReadOnly);

        panel.SetRating(3);
        panel.SetNote("una nota");
        panel.SetPlace("España › Madrid");

        Assert.Equal(0, catalog.GetPhoto(id)!.Rating);
        Assert.Null(catalog.GetPhoto(id)!.Note);
        Assert.Null(catalog.GetPhoto(id)!.PlaceId);
        services.CloseCollection();
    }
}
