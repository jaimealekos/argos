using System.IO;
using System.Text.Json;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Viewer;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Viewer;

public class ViewerViewModelTests
{
    [Fact]
    public async Task NextAndPreviousCommands_WrapAroundTheListAndNotify()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        var vm = new ViewerViewModel(services, ids, 0);

        var wraps = new List<bool>();
        vm.WrappedAround += (_, toStart) => wraps.Add(toStart);

        Assert.EndsWith("· 1 de 3", vm.Title);
        vm.NextCommand.Execute(null);
        vm.NextCommand.Execute(null);
        Assert.EndsWith("· 3 de 3", vm.Title);
        Assert.Empty(wraps);
        Assert.True(vm.NextCommand.CanExecute(null));

        vm.NextCommand.Execute(null);
        Assert.Equal(0, vm.Index);
        Assert.Equal(new[] { true }, wraps);

        Assert.True(vm.PreviousCommand.CanExecute(null));
        vm.PreviousCommand.Execute(null);
        Assert.Equal(2, vm.Index);
        Assert.EndsWith("· 3 de 3", vm.Title);
        Assert.Equal(new[] { true, false }, wraps);
        services.CloseCollection();
    }

    [Fact]
    public async Task SinglePhoto_DoesNotWrapNorNotify()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        bool wrapped = false;
        vm.WrappedAround += (_, _) => wrapped = true;

        vm.NextCommand.Execute(null);
        vm.PreviousCommand.Execute(null);

        Assert.Equal(0, vm.Index);
        Assert.False(wrapped);
        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.False(vm.PreviousCommand.CanExecute(null));
        services.CloseCollection();
    }

    [Fact]
    public async Task NameFaceCommand_CreatesPersonAndUndoRevertsEverythingInOneStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        long faceId = ViewerTestSupport.AddFace(services, photoId);

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        dialogs.PromptResult = "Ana";

        vm.NameFaceCommand.Execute(Assert.Single(vm.Faces));

        Face face = services.Session.Db.Catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Confirmed, face.State);
        long personId = face.PersonId!.Value;
        Assert.Equal("Ana", services.Session.Db.Catalog.GetPerson(personId)!.Name);

        services.Session.Db.Undo.Undo();

        Assert.Null(services.Session.Db.Catalog.GetPerson(personId));
        Assert.Equal(FaceState.Unconfirmed, services.Session.Db.Catalog.GetFace(faceId)!.State);
        services.CloseCollection();
    }

    [Fact]
    public async Task AddManualFace_WithoutName_StaysUnconfirmedAndIsManual()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        dialogs.PromptResult = null;

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        vm.AddManualFace(new NormRect(0.2, 0.2, 0.2, 0.2));

        FaceBoxViewModel added = Assert.Single(vm.Faces);
        Face row = services.Session.Db.Catalog.GetFace(added.FaceId)!;
        Assert.Equal(FaceSource.Manual, row.Source);
        Assert.Equal(FaceState.Unconfirmed, row.State);
        Assert.Equal("Sin nombre", added.Label);
        services.CloseCollection();
    }

    [Fact]
    public async Task AddManualFace_WithName_BecomesConfirmed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        dialogs.PromptResult = "Ana";

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        vm.AddManualFace(new NormRect(0.2, 0.2, 0.2, 0.2));

        FaceBoxViewModel added = Assert.Single(vm.Faces);
        Face row = services.Session.Db.Catalog.GetFace(added.FaceId)!;
        Assert.Equal(FaceState.Confirmed, row.State);
        Assert.NotNull(row.PersonId);
        services.CloseCollection();
    }

    [Fact]
    public async Task DeleteFaceCommand_RemovesTheFaceAndUndoRestoresIt()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        dialogs.PromptResult = null;

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        vm.AddManualFace(new NormRect(0.2, 0.2, 0.2, 0.2));
        long faceId = Assert.Single(vm.Faces).FaceId;

        vm.DeleteFaceCommand.Execute(vm.Faces[0]);

        Assert.Empty(vm.Faces);
        Assert.Null(services.Session.Db.Catalog.GetFace(faceId));

        services.Session.Db.Undo.Undo();

        Assert.NotNull(services.Session.Db.Catalog.GetFace(faceId));
        services.CloseCollection();
    }

    [Fact]
    public async Task ConfirmSuggestionCommand_AssignsTheSuggestedPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        long personId = services.Session.Db.Catalog.CreatePerson("Ana");
        long faceId = ViewerTestSupport.AddFace(services, photoId, FaceState.Unconfirmed, FaceSource.Detector);
        services.Session.Db.Catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, 0.87) });

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        FaceBoxViewModel suggested = Assert.Single(vm.Faces);
        Assert.Contains("Ana", suggested.Label);

        vm.ConfirmSuggestionCommand.Execute(suggested);

        Face row = services.Session.Db.Catalog.GetFace(faceId)!;
        Assert.Equal(FaceState.Confirmed, row.State);
        Assert.Equal(personId, row.PersonId);
        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnly_DisablesAllEditCommands()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession.Open(tmp.Root))
        {
            // Primera apertura en escritura: crea argos.db.
        }

        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        Assert.True(services.Session!.ReadOnly);

        var vm = new ViewerViewModel(services, new[] { 1L }, 0);
        FaceBoxViewModel face = MakeFace();

        Assert.False(vm.NameFaceCommand.CanExecute(face));
        Assert.False(vm.ConfirmSuggestionCommand.CanExecute(face));
        Assert.False(vm.UnassignFaceCommand.CanExecute(face));
        Assert.False(vm.IgnoreFaceCommand.CanExecute(face));
        Assert.False(vm.DeleteFaceCommand.CanExecute(face));
        services.CloseCollection();
    }

    [Fact]
    public async Task OrganizeModeFalse_DisablesAllEditCommands()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        ViewerTestSupport.AddFace(services, photoId);
        services.UpdateSettings(settings => settings with { OrganizeMode = false });

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        FaceBoxViewModel face = Assert.Single(vm.Faces);

        Assert.False(vm.NameFaceCommand.CanExecute(face));
        Assert.False(vm.ConfirmSuggestionCommand.CanExecute(face));
        Assert.False(vm.UnassignFaceCommand.CanExecute(face));
        Assert.False(vm.IgnoreFaceCommand.CanExecute(face));
        Assert.False(vm.DeleteFaceCommand.CanExecute(face));

        vm.AddManualFace(new NormRect(0.2, 0.2, 0.2, 0.2));
        Assert.Single(vm.Faces);
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowFaces_PersistsAndReloadsFromTheSharedPreference()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        Assert.False(vm.ShowFaces);

        vm.ShowFaces = true;
        Assert.Equal("1", services.Session.Db.Catalog.GetSetting("viewer.show_faces"));

        var reopened = new ViewerViewModel(services, new[] { photoId }, 0);
        Assert.True(reopened.ShowFaces);
        services.CloseCollection();
    }

    [Fact]
    public async Task EmptyList_HasNoPhotoAndNoFaces()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);

        var vm = new ViewerViewModel(services, Array.Empty<long>(), 0);

        Assert.Equal(0, vm.PhotoId);
        Assert.Equal(string.Empty, vm.Title);
        Assert.Empty(vm.Faces);
        Assert.False(vm.HasFaces);
        Assert.False(vm.NextCommand.CanExecute(null));
        Assert.False(vm.LastCommand.CanExecute(null));
        services.CloseCollection();
    }

    [Fact]
    public async Task StartIndexOutOfRange_IsClamped()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        var high = new ViewerViewModel(services, ids, 99);
        var low = new ViewerViewModel(services, ids, -5);

        Assert.Equal(2, high.Index);
        Assert.Equal(0, low.Index);
        services.CloseCollection();
    }

    [Fact]
    public async Task FirstLastAndPreviousCommands_MoveThroughTheList()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
        var vm = new ViewerViewModel(services, ids, 2);
        bool wrapped = false;
        vm.WrappedAround += (_, _) => wrapped = true;

        vm.FirstCommand.Execute(null);
        Assert.Equal(0, vm.Index);
        Assert.False(vm.FirstCommand.CanExecute(null));

        vm.LastCommand.Execute(null);
        Assert.Equal(2, vm.Index);
        Assert.False(vm.LastCommand.CanExecute(null));

        vm.PreviousCommand.Execute(null);
        Assert.Equal(1, vm.Index);
        Assert.False(wrapped);
        services.CloseCollection();
    }

    [Fact]
    public async Task MissingFile_SetsImageError()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        File.Delete(tmp.PathOf("A/1.jpg"));

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);

        Assert.True(await ViewerTestSupport.WaitUntilAsync(() => !string.IsNullOrEmpty(vm.ImageError),
            TimeSpan.FromSeconds(5)));
        Assert.Contains("No se pudo abrir esta imagen", vm.ImageError);
        services.CloseCollection();
    }

    [Fact]
    public async Task MoveFace_StoresTheRectUndoingUserRotation()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, _) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.Session.Db.Catalog.SetUserRotation(new[] { photoId }, 90);
        long faceId = ViewerTestSupport.AddFace(services, photoId);

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        var display = new NormRect(0.4, 0.1, 0.4, 0.3);
        vm.MoveFace(faceId, display);

        NormRect expected = FaceRotation.ForStorage(display, 90);
        NormRect stored = services.Session.Db.Catalog.GetFace(faceId)!.Rect;
        Assert.Equal(expected.X, stored.X, 9);
        Assert.Equal(expected.Y, stored.Y, 9);
        Assert.Equal(expected.W, stored.W, 9);
        Assert.Equal(expected.H, stored.H, 9);
        services.CloseCollection();
    }

    [Fact]
    public async Task AddManualFace_WithoutName_UndoRemovesTheFace()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        (AppServices services, FakeDialogService dialogs) = await ViewerTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        dialogs.PromptResult = null;

        var vm = new ViewerViewModel(services, new[] { photoId }, 0);
        vm.AddManualFace(new NormRect(0.2, 0.2, 0.2, 0.2));
        long faceId = Assert.Single(vm.Faces).FaceId;

        services.Session.Db.Undo.Undo();

        Assert.Null(services.Session.Db.Catalog.GetFace(faceId));
        services.CloseCollection();
    }

    private static FaceBoxViewModel MakeFace() => new(
        new Face(1, 1, new NormRect(0.1, 0.1, 0.2, 0.2), null, FaceState.Unconfirmed, FaceSource.Manual,
            null, null, null, null, 0),
        null, null, 0);
}
