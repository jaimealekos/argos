using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Viewer;
using Argos.App.Viewer;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Cerrar la caja de nombre de una cara manual al perder el foco (tarea 96): vacía se descarta
/// como Esc, con texto se guarda tal cual sin aceptar la sugerencia, y el cambio de foto o de
/// pantalla se comporta igual que el clic fuera.
/// </summary>
public class PreviewFaceCommitOnFocusLostTests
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

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FocusLost_WithBlankText_DiscardsTheDraftWithoutSaving(string text)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = text;

        bool saved = await panel.CommitOrCancelOnFocusLostAsync();

        Assert.False(saved);
        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);
        Assert.Empty(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Empty(services.Session.Db.Catalog.GetPeople());

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task FocusLost_WithTypedText_SavesItWithoutAcceptingTheSuggestion()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs, PreviewPanelViewModel panel, long photoId) =
            await OpenWithSinglePhotoAsync(tmp);
        services.Session!.Db.Catalog.CreatePerson("Ana María");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";
        Assert.Equal("Ana María", panel.FaceNameSuggestion);

        bool saved = await panel.CommitOrCancelOnFocusLostAsync();

        Assert.True(saved);
        Assert.False(panel.IsFaceLabelOpen);
        Face face = Assert.Single(services.Session.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Equal(FaceState.Confirmed, face.State);
        Person person = services.Session.Db.Catalog.GetPeople().Single(candidate => candidate.Id == face.PersonId);
        Assert.Equal("Ana", person.Name);
        Assert.Contains(dialogs.Toasts, toast => toast.Contains("Ana"));
        Assert.DoesNotContain(dialogs.Toasts, toast => toast.Contains("Ana María"));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task FocusLost_WithAnExistingName_AssignsThatPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        long anaId = services.Session!.Db.Catalog.CreatePerson("Ana");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "ana";

        Assert.True(await panel.CommitOrCancelOnFocusLostAsync());

        Face face = Assert.Single(services.Session.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Equal(anaId, face.PersonId);
        Assert.Single(services.Session.Db.Catalog.GetPeople());

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task FocusLost_WithoutAnOpenBox_DoesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);

        Assert.False(await panel.CommitOrCancelOnFocusLostAsync());
        Assert.Empty(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task FocusLost_CalledTwice_SavesTheFaceOnlyOnce()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";

        Assert.True(await panel.CommitOrCancelOnFocusLostAsync());
        Assert.False(await panel.CommitOrCancelOnFocusLostAsync());
        Assert.Single(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ChangingThePhoto_WithText_SavesTheFaceBeforeShowingTheNewOne()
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
        panel.FaceName = "Ana";

        panel.Show(new[] { new PreviewItem(ids[1], "2.jpg") });
        await panel.WaitForFaceCommitAsync();

        Face face = Assert.Single(services.Session.Db.Catalog.GetFacesForPhoto(ids[0]));
        Assert.Equal("Ana", Assert.Single(services.Session.Db.Catalog.GetPeople()).Name);
        Assert.Empty(services.Session.Db.Catalog.GetFacesForPhoto(ids[1]));
        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);
        Assert.Equal(ids[1], Assert.Single(panel.Tiles).PhotoId);

        panel.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ClearingThePreview_WithText_SavesTheFace()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";

        panel.Clear();
        await panel.WaitForFaceCommitAsync();

        Assert.Single(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.False(panel.IsFaceLabelOpen);

        panel.Dispose();
        services.CloseCollection();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DisposingThePanel_WithBlankText_DiscardsTheDraftWithoutSaving(string text)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = text;

        panel.Dispose();
        await panel.WaitForFaceCommitAsync();

        Assert.False(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceDraftRect);
        Assert.Empty(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Empty(services.Session.Db.Catalog.GetPeople());
        services.CloseCollection();
    }

    [Fact]
    public async Task DisposingThePanel_WithText_SavesTheFace()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";

        panel.Dispose();
        await panel.WaitForFaceCommitAsync();

        Face face = Assert.Single(services.Session!.Db.Catalog.GetFacesForPhoto(photoId));
        Assert.Equal("Ana", Assert.Single(services.Session.Db.Catalog.GetPeople()).Name);
        Assert.Equal(face.PersonId, services.Session.Db.Catalog.GetPeople().Single().Id);
        services.CloseCollection();
    }

    [Fact]
    public async Task AcceptingTheSuggestion_FillsTheBoxAndKeepsItOpen()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _, PreviewPanelViewModel panel, long photoId) = await OpenWithSinglePhotoAsync(tmp);
        services.Session!.Db.Catalog.CreatePerson("Ana María");

        panel.BeginManualFace(photoId, Draft);
        await panel.WaitForPeopleAsync();
        panel.FaceName = "Ana";

        Assert.True(panel.AcceptFaceNameSuggestion());
        Assert.Equal("Ana María", panel.FaceName);
        Assert.True(panel.IsFaceLabelOpen);
        Assert.Null(panel.FaceNameSuggestion);
        Assert.Empty(services.Session.Db.Catalog.GetFacesForPhoto(photoId));

        panel.Dispose();
        services.CloseCollection();
    }
}
