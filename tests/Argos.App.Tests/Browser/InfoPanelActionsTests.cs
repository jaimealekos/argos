using Argos.App.Browser;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Acciones del panel de información: lugar, grabaciones y errores de imagen.</summary>
public class InfoPanelActionsTests
{
    [Fact]
    public async Task SetPlace_SetsHierarchicalPlaceAndIsUndoable()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { id });

        panel.SetPlace("España › Madrid › Casa");

        Assert.Equal("España › Madrid › Casa", panel.PlacePath);
        long placeId = catalog.GetPhoto(id)!.PlaceId!.Value;
        Assert.Equal("España › Madrid › Casa", catalog.PlacePath(placeId));
        Assert.True(services.Session.Db.Undo.CanUndo);

        services.Session.Db.Undo.Undo();
        Assert.Null(catalog.GetPhoto(id)!.PlaceId);
        services.CloseCollection();
    }

    [Fact]
    public async Task Recordings_ExposeTitleDurationAndPath()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(id, "voz-1.m4a", 154000);

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { id });

        RecordingRow row = Assert.Single(panel.Recordings);
        Assert.Equal("Grabación 1", row.Title);
        Assert.Contains("2:34", row.Subtitle);
        Assert.EndsWith("voz-1.m4a", row.Path);
        services.CloseCollection();
    }

    [Fact]
    public async Task PlayRecording_InvokesPlayerWithResolvedPath()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long id = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(id, "voz-1.m4a", 1000);

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { id });

        string? played = null;
        panel.PlaybackHook = path => played = path;
        panel.PlayRecordingCommand.Execute(panel.Recordings[0]);

        Assert.NotNull(played);
        Assert.EndsWith("voz-1.m4a", played);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetImageError_OnlyAppliesToTheSingleSelectedPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long first = photos[0].Id;
        long second = photos[1].Id;

        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { first });

        panel.SetImageError(second, "No se pudo leer esta imagen: dañada");
        Assert.Null(panel.ImageError);

        panel.SetImageError(first, "No se pudo leer esta imagen: dañada");
        Assert.Equal("No se pudo leer esta imagen: dañada", panel.ImageError);

        // Al cambiar de selección el error se limpia.
        panel.Show(new[] { second });
        Assert.Null(panel.ImageError);
        services.CloseCollection();
    }
}
