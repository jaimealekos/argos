using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Viewer;
using Argos.App.Viewer;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Rectángulos de cara en la vista previa de Carpetas (tarea 30): preferencia compartida con el
/// visor, carga en segundo plano de las caras de las fotos mostradas y orientación de usuario.
/// </summary>
public class PreviewFacesTests
{
    [Fact]
    public async Task ToggleFacesCommand_FlipsAndPersistsTheSharedPreference()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(services.Session!.Db.Catalog.GetPhotos().Single().Id, "1.jpg") });

        Assert.False(panel.ShowFaces);

        panel.ToggleFacesCommand.Execute(null);
        Assert.True(panel.ShowFaces);
        Assert.Equal("1", services.Session.Db.Catalog.GetSetting("viewer.show_faces"));

        panel.ToggleFacesCommand.Execute(null);
        Assert.False(panel.ShowFaces);
        Assert.Equal("0", services.Session.Db.Catalog.GetSetting("viewer.show_faces"));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowFaces_LoadsTheFacesOfTheShownPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        long faceId = ViewerTestSupport.AddFace(services, photoId);

        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(photoId, "1.jpg") });
        panel.ShowFaces = true;
        await panel.WaitForFacesAsync();

        FaceBoxViewModel face = Assert.Single(panel.Tiles[0].Faces);
        Assert.Equal(faceId, face.FaceId);
        Assert.Equal("Sin nombre", face.Label);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowFaces_LoadsTheFacesOfBothMosaicPhotos()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        long firstFace = ViewerTestSupport.AddFace(services, ids[0]);
        long secondFace = ViewerTestSupport.AddFace(services, ids[1]);

        var panel = new PreviewPanelViewModel(services);
        panel.Show(ids.Select(id => new PreviewItem(id, "f.jpg")).ToArray());
        panel.ShowFaces = true;
        await panel.WaitForFacesAsync();

        Assert.Equal(2, panel.Tiles.Count);
        Assert.Equal(firstFace, Assert.Single(panel.Tiles[0].Faces).FaceId);
        Assert.Equal(secondFace, Assert.Single(panel.Tiles[1].Faces).FaceId);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task Viewer_TogglingFaces_UpdatesAnOpenPreview()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(ids[0], "1.jpg") });
        Assert.False(panel.ShowFaces);

        var viewer = new ViewerViewModel(services, ids, 0);
        viewer.ShowFaces = true;
        Assert.True(panel.ShowFaces);

        viewer.ShowFaces = false;
        Assert.False(panel.ShowFaces);

        viewer.Dispose();
        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowFaces_AppliesTheUserRotationToTheFaceRect()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.Session.Db.Catalog.SetUserRotation(new[] { photoId }, 90);
        long faceId = ViewerTestSupport.AddFace(services, photoId);

        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(photoId, "1.jpg") });
        panel.ShowFaces = true;
        await panel.WaitForFacesAsync();

        FaceBoxViewModel face = Assert.Single(panel.Tiles[0].Faces);
        NormRect stored = services.Session.Db.Catalog.GetFace(faceId)!.Rect;
        NormRect expected = FaceRotation.ForDisplay(stored, 90);
        Assert.Equal(expected.X, face.Rect.X, 9);
        Assert.Equal(expected.Y, face.Rect.Y, 9);
        Assert.Equal(expected.W, face.Rect.W, 9);
        Assert.Equal(expected.H, face.Rect.H, 9);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ViewerAndPreview_ShareTheShowFacesPreference()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        var viewer = new ViewerViewModel(services, ids, 0);
        Assert.False(viewer.ShowFaces);

        viewer.ShowFaces = true;
        var panel = new PreviewPanelViewModel(services);
        Assert.True(panel.ShowFaces);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task WithoutSelection_TheFacesToggleIsDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var panel = new PreviewPanelViewModel(services);
        Assert.False(panel.CanToggleFaces);

        panel.Show(new[] { new PreviewItem(services.Session!.Db.Catalog.GetPhotos().Single().Id, "1.jpg") });
        Assert.True(panel.CanToggleFaces);

        panel.Dispose();
        services.CloseCollection();
    }
}
