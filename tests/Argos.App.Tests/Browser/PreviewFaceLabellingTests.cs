using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Viewer;
using Argos.App.Viewer;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Cara manual en la vista previa de Carpetas (tarea 91): rectángulo dibujado con el ratón,
/// autocompletado de nombres existentes, Esc, Intro con y sin sugerencia y guardado confirmado.
/// </summary>
public class PreviewFaceLabellingTests
{
    private static readonly NormRect Draft = new(0.2, 0.25, 0.3, 0.4);

    private static async Task<(AppServices Services, FakeDialogService Dialogs, PreviewPanelViewModel Panel, long PhotoId)>
        OpenWithSinglePhotoAsync(TempCollection tmp)
    {
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(photoId, "1.jpg") });
        return (services, dialogs, panel, photoId);
    }

    [Fact]
    public async Task BeginManualFace_OnTheOnlyPhoto_OpensTheNameBoxWithTheDraft()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);

        bool opened = panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();

        Assert.True(opened);
        Assert.True(panel.IsFaceLabelOpen);
        Assert.Equal(photoId, panel.FaceDraftPhotoId);
        Assert.Equal(Draft, panel.FaceDraftRect!.Value);
        Assert.Equal(string.Empty, panel.FaceName);

        panel.Dispose();
        services.CloseCollection();
    }

    [Theory]
    [InlineData(0.009, 0.2)]
    [InlineData(0.2, 0.004)]
    public async Task BeginManualFace_TooSmall_IsAClickAndOpensNothing(double width, double height)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);

        Assert.False(panel.BeginManualFace(photoId, new NormRect(0.2, 0.2, width, height)));
        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task BeginManualFace_InAMosaic_OpensNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        var panel = new PreviewPanelViewModel(services);
        panel.Show(ids.Select(id => new PreviewItem(id, "f.jpg")).ToArray());

        Assert.False(panel.BeginManualFace(ids[0], Draft));
        Assert.False(panel.IsFaceLabelOpen);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task Autocomplete_UsesThePrefixIgnoringCaseAndAccents()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        services.Session!.Db.Catalog.CreatePerson("Carlos");
        services.Session.Db.Catalog.CreatePerson("Ángela");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();

        panel.FaceName = "car";
        Assert.Equal("Carlos", panel.FaceNameSuggestion);
        Assert.True(panel.HasFaceNameSuggestion);

        panel.FaceName = "ANG";
        Assert.Equal("Ángela", panel.FaceNameSuggestion);

        panel.FaceName = "Carlos";
        Assert.Null(panel.FaceNameSuggestion);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task Escape_DiscardsTheRectangleAndDoesNotWriteAnything()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        services.Session!.Db.Catalog.CreatePerson("Carlos");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Carlos";

        panel.CancelFaceLabel();

        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);
        Assert.Empty(services.Session.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Single(services.Session.Db.Catalog.GetPeople());

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task EnterWithoutSuggestion_SavesAManualConfirmedFaceWithANewPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs, PreviewPanelViewModel panel, long photoId) =
            await OpenWithSinglePhotoAsync(tmp);
        int facesChanged = 0;
        services.FacesChanged += (_, _) => facesChanged++;

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Nueva Persona";
        Assert.Null(panel.FaceNameSuggestion);

        bool saved = await panel.AcceptFaceNameAsync();

        Assert.True(saved);
        Assert.False(panel.IsFaceLabelOpen);
        Face face = Assert.Single(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Equal(FaceSource.Manual, face.Source);
        Assert.Equal(FaceState.Confirmed, face.State);
        Person person = Assert.Single(services.Session.Db.Catalog.GetPeople());
        Assert.Equal("Nueva Persona", person.Name);
        Assert.Equal(person.Id, face.PersonId);
        Assert.Equal(1, facesChanged);
        Assert.Contains(dialogs.Toasts, toast => toast.Contains("Nueva Persona"));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task EnterWithSuggestion_CompletesFirstAndTheSecondEnterSavesWithTheExistingPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs, PreviewPanelViewModel panel, long photoId) =
            await OpenWithSinglePhotoAsync(tmp);
        long carlosId = services.Session!.Db.Catalog.CreatePerson("Carlos");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "car";
        Assert.Equal("Carlos", panel.FaceNameSuggestion);

        bool first = await panel.AcceptFaceNameAsync();
        Assert.False(first);
        Assert.True(panel.IsFaceLabelOpen);
        Assert.Equal("Carlos", panel.FaceName);
        Assert.Null(panel.FaceNameSuggestion);

        bool second = await panel.AcceptFaceNameAsync();

        Assert.True(second);
        Face face = Assert.Single(services.Session.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Equal(FaceState.Confirmed, face.State);
        Assert.Equal(FaceSource.Manual, face.Source);
        Assert.Equal(carlosId, face.PersonId);
        Assert.Single(services.Session.Db.Catalog.GetPeople());
        Assert.Contains(dialogs.Toasts, toast => toast.Contains("Carlos"));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ExactExistingName_IsNotExtendedAndEnterSavesIt()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        long carlosId = services.Session!.Db.Catalog.CreatePerson("Carlos");
        services.Session.Db.Catalog.CreatePerson("Carlos Pérez");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "carlos";
        Assert.Null(panel.FaceNameSuggestion);

        Assert.True(await panel.AcceptFaceNameAsync());
        Assert.Contains(services.Session.Db.Catalog.GetFaces(new Argos.Core.Storage.FaceQuery(PhotoIds: new[] { photoId })),
            face => face.PersonId == carlosId);

        services.CloseCollection();
    }

    [Fact]
    public async Task Saving_UsesTheStoredRectUndoingTheUserRotation()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        services.Session!.Db.Catalog.SetUserRotation(new[] { photoId }, 90);

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";
        Assert.True(await panel.AcceptFaceNameAsync());

        Face face = Assert.Single(services.Session.Db.Catalog.GetFacesForPhoto(photoId));
        NormRect expected = FaceRotation.ForStorage(Draft, 90);
        Assert.Equal(expected.X, face.Rect.X, 9);
        Assert.Equal(expected.Y, face.Rect.Y, 9);
        Assert.Equal(expected.W, face.Rect.W, 9);
        Assert.Equal(expected.H, face.Rect.H, 9);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ChangingTheSelection_CancelsAnOpenNameBox()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(ids[0], "1.jpg") });
        panel.BeginManualFace(ids[0], Draft);
        await panel.WaitForPeopleAsync();

        panel.Show(new[] { new PreviewItem(ids[1], "2.jpg") });

        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);

        panel.Dispose();
        services.CloseCollection();
    }
    [Fact]
    public async Task BeginManualFace_InReadOnly_OpensNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var panel = new PreviewPanelViewModel(services);
        panel.Show(new[] { new PreviewItem(photoId, "1.jpg") });

        Assert.False(panel.CanDrawManualFace);
        Assert.False(panel.BeginManualFace(photoId, Draft));
        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);

        panel.Dispose();
        services.CloseCollection();
    }

}
