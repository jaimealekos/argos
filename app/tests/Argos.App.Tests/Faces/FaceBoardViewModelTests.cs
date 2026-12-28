using Argos.App.Tests.Common;
using Argos.App.Faces;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Faces;

public class FaceBoardViewModelTests
{
    [Fact]
    public async Task ConfirmWithoutSelection_ConfirmsWholeGroupAndMovesToNext()
    {
        using var tmp = new TempCollection();
        for (int i = 1; i <= 5; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long luis = services.Session.Db.Catalog.CreatePerson("Luis");

        long p1 = FacesTestSupport.PhotoId(services, "A/f1.jpg");
        long p2 = FacesTestSupport.PhotoId(services, "A/f2.jpg");
        long p3 = FacesTestSupport.PhotoId(services, "A/f3.jpg");
        long p4 = FacesTestSupport.PhotoId(services, "A/f4.jpg");
        long p5 = FacesTestSupport.PhotoId(services, "A/f5.jpg");
        FacesTestSupport.AddFace(services, p1, ana, 0.90);
        FacesTestSupport.AddFace(services, p2, ana, 0.80);
        FacesTestSupport.AddFace(services, p3, ana, 0.70);
        FacesTestSupport.AddFace(services, p4, luis, 0.85);
        FacesTestSupport.AddFace(services, p5, luis, 0.75);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.Equal(2, board.Suggestions.Count);
        Assert.Equal(ana, board.Suggestions[0].PersonId);
        Assert.Equal(3, board.Suggestions[0].Count);
        Assert.Equal(luis, board.Suggestions[1].PersonId);
        Assert.NotNull(board.SelectedGroup);
        Assert.Equal(ana, board.SelectedGroup!.PersonId);

        await board.ConfirmCommand.ExecuteAsync(null);

        Assert.DoesNotContain(board.Suggestions, g => g.PersonId == ana);
        Assert.Equal(3, FacesTestSupport.ConfirmedFor(services, ana));
        Assert.NotNull(board.SelectedGroup);
        Assert.Equal(luis, board.SelectedGroup!.PersonId);

        services.CloseCollection();
    }

    [Fact]
    public async Task RemoveSelected_ReturnsToLooseAndUndoRestoresTheSuggestion()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.8);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"), ana, 0.7);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Equal(ana, board.SelectedGroup!.PersonId);

        board.Faces[0].IsSelected = true;
        board.Faces[1].IsSelected = true;
        await board.RemoveCommand.ExecuteAsync(null);

        Assert.NotNull(board.Loose);
        Assert.Equal(2, board.Loose!.Count);
        Assert.Equal(1, board.Suggestions.Single(g => g.PersonId == ana).Count);

        await board.UndoCommand.ExecuteAsync(null);

        Assert.Null(board.Loose);
        Assert.Equal(3, board.Suggestions.Single(g => g.PersonId == ana).Count);

        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WithoutFaces_SectionsAreEmpty()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.False(board.HasSuggestions);
        Assert.False(board.HasUnnamedGroups);
        Assert.Empty(board.LooseItems);
        Assert.Null(board.Loose);

        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WithOnlySuggestions_HasSuggestionsButNoUnnamedGroups()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.True(board.HasSuggestions);
        Assert.False(board.HasUnnamedGroups);
        Assert.Empty(board.LooseItems);

        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WithOnlyClusters_HasUnnamedGroupsButNoSuggestions()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        tmp.WriteJpeg("A/f1.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 3);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), clusterId: 3);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.False(board.HasSuggestions);
        Assert.True(board.HasUnnamedGroups);
        Assert.Empty(board.LooseItems);

        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WithOnlyLooseFaces_LooseItemsHoldsTheSameSingleGroup()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.NotNull(board.Loose);
        Assert.Same(board.Loose, Assert.Single(board.LooseItems));
        Assert.True(board.HasUnnamedGroups);
        Assert.False(board.HasSuggestions);

        services.CloseCollection();
    }

    [Fact]
    public async Task AssignPerson_WithAnUnknownName_CreatesThePersonWithTheWholeCluster()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        var (services, dialogs) = await FacesTestSupport.OpenAsync(tmp);

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 7);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), clusterId: 7);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"), clusterId: 7);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Single(board.Clusters);
        Assert.Equal("cluster:7", board.SelectedGroup!.Key);

        dialogs.PromptResult = "Ana";
        await board.AssignPersonCommand.ExecuteAsync(null);

        long? ana = services.Session!.Db.Catalog.FindPersonByName("Ana")?.Id;
        Assert.NotNull(ana);
        Assert.Equal(3, FacesTestSupport.ConfirmedFor(services, ana!.Value));
        Assert.Empty(board.Clusters);

        services.CloseCollection();
    }

    [Fact]
    public async Task ConfirmAllAbove_ConfirmsOnlyVeryConfidentSuggestions()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.90);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.50);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"), ana, 0.80);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        await board.ConfirmAllAboveCommand.ExecuteAsync(null);

        Assert.Equal(2, FacesTestSupport.ConfirmedFor(services, ana));
        IReadOnlyList<Face> remaining = services.Session.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed));
        Assert.Single(remaining);

        services.CloseCollection();
    }

    [Fact]
    public async Task ConfirmAllAbove_ConfirmsExactlyAtTheSixtyPercentLimit()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 2; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.60);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.59);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        await board.ConfirmAllAboveCommand.ExecuteAsync(null);

        Assert.Equal(1, FacesTestSupport.ConfirmedFor(services, ana));
        IReadOnlyList<Face> remaining = services.Session.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed));
        Assert.Single(remaining);

        services.CloseCollection();
    }

    [Fact]
    public async Task Action_ShowsToastWithUndo()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.90);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        await board.ConfirmCommand.ExecuteAsync(null);

        Assert.Contains(dialogs.ToastDetails, toast => toast.ActionText == "Deshacer");

        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnly_BoardCommandsAreDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenReadOnlyAsync(tmp);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.True(services.Session!.ReadOnly);
        Assert.False(board.CanEdit);
        Assert.False(board.ConfirmCommand.CanExecute(null));
        Assert.False(board.AssignPersonCommand.CanExecute(null));
        Assert.False(board.RemoveCommand.CanExecute(null));
        Assert.False(board.IgnoreCommand.CanExecute(null));
        Assert.False(board.ConfirmAllAboveCommand.CanExecute(null));
        Assert.False(board.RecomputeCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task RemoveWithoutSelection_IsDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.90);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.False(board.RemoveCommand.CanExecute(null));
        board.Faces[0].IsSelected = true;
        Assert.True(board.RemoveCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task EmptyStates_ChangeWhenAllFacesAreNamed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Contains("no ha buscado caras", board.EmptyTitle);

        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long faceId = FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"));
        services.Session.Db.Catalog.AssignFaces(new[] { faceId }, ana);

        await board.ReloadAsync();
        Assert.Equal("Todas las caras tienen nombre", board.EmptyTitle);

        services.CloseCollection();
    }

    [Fact]
    public async Task NoGroup_ActionCommandsAreDisabledUntilAGroupIsLoaded()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.Null(board.SelectedGroup);
        Assert.False(board.HasFaces);
        Assert.False(board.ConfirmCommand.CanExecute(null));
        Assert.False(board.AssignPersonCommand.CanExecute(null));
        Assert.False(board.IgnoreCommand.CanExecute(null));
        Assert.False(board.RemoveCommand.CanExecute(null));

        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);
        await board.ReloadAsync();

        Assert.NotNull(board.SelectedGroup);
        Assert.True(board.ConfirmCommand.CanExecute(null));
        Assert.True(board.AssignPersonCommand.CanExecute(null));
        Assert.False(board.IgnoreCommand.CanExecute(null));
        Assert.False(board.RemoveCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task Separate_MovesSelectedFacesToOwnGroupAndUndoRestores()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 7);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), clusterId: 7);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"), clusterId: 7);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Single(board.Clusters);
        Assert.False(board.SeparateCommand.CanExecute(null));

        board.Faces[0].IsSelected = true;
        board.Faces[1].IsSelected = true;
        Assert.True(board.SeparateCommand.CanExecute(null));
        await board.SeparateCommand.ExecuteAsync(null);

        Assert.Equal(2, board.Clusters.Count);

        await board.UndoCommand.ExecuteAsync(null);

        Assert.Single(board.Clusters);
        services.CloseCollection();
    }

    [Fact]
    public async Task AssignPerson_JoinsTheGroupAndUndoRestores()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 4; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        var (services, dialogs) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long luis = services.Session.Db.Catalog.CreatePerson("Luis");

        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.8);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"), luis, 0.85);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Equal(ana, board.SelectedGroup!.PersonId);

        dialogs.PromptResult = "Luis";
        await board.AssignPersonCommand.ExecuteAsync(null);

        Assert.Equal(2, FacesTestSupport.ConfirmedFor(services, luis));
        Assert.Equal(0, FacesTestSupport.ConfirmedFor(services, ana));
        Assert.Equal(0, FacesTestSupport.ConfirmedFor(services, ana));

        await board.UndoCommand.ExecuteAsync(null);

        Assert.Equal(0, FacesTestSupport.ConfirmedFor(services, luis));
        Assert.Contains(board.Suggestions, group => group.PersonId == ana && group.Count == 2);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WhenTheQueryFails_ShowsAVisibleMessage()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        var board = new FaceBoardViewModel(services);

        ConnectionBreaker.Close(services.Session!.Db.Catalog.Connection);
        try
        {
            await board.ReloadAsync();

            Assert.Contains(dialogs.Errors, error => error.Title == "No se pudieron mostrar las caras");
        }
        finally
        {
            services.Session!.Db.Catalog.Connection.Open();
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Confirm_OnlyExistsInSuggestionGroups()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        tmp.WriteJpeg("A/f1.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 4);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.8);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        board.SelectedGroup = board.Suggestions.Single();
        Assert.True(board.ConfirmCommand.CanExecute(null));
        Assert.Equal("Sí, es Ana", board.ConfirmText);

        board.SelectedGroup = board.Clusters.Single();
        Assert.False(board.ConfirmCommand.CanExecute(null));
        Assert.Equal(string.Empty, board.ConfirmText);
        Assert.True(board.AssignPersonCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task AssignPerson_WithAnExistingNameInOtherCase_JoinsThatPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        long carlos = services.Session!.Db.Catalog.CreatePerson("Carlos Lema");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 5);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        dialogs.PromptResult = "carlos lema";

        await board.AssignPersonCommand.ExecuteAsync(null);

        Assert.Single(services.Session.Db.Catalog.GetPeople());
        Assert.Equal(1, FacesTestSupport.ConfirmedFor(services, carlos));

        services.CloseCollection();
    }

    [Fact]
    public async Task Ignore_InAClusterWithoutSelection_IgnoresTheWholeGroup()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        for (int i = 0; i < 3; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 9);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.True(board.IsCluster);
        Assert.True(board.IgnoreCommand.CanExecute(null));

        await board.IgnoreCommand.ExecuteAsync(null);

        Assert.Equal(3, services.Session!.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Ignored)).Count);
        Assert.Empty(board.Clusters);
        Assert.Contains(dialogs.Toasts, toast => toast == "Grupo ignorado: 3 caras");

        services.CloseCollection();
    }

    [Fact]
    public async Task AssignPerson_WithNoSelection_AssignsTheWholeCluster()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        for (int i = 0; i < 3; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 6);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        dialogs.PromptResult = "Ana";

        await board.AssignPersonCommand.ExecuteAsync(null);

        Assert.Equal(3, FacesTestSupport.ConfirmedFor(services, ana));
        Assert.Contains(dialogs.Toasts, toast => toast == "3 caras asignadas a Ana");

        services.CloseCollection();
    }

    [Fact]
    public async Task RemoveWithTheCursor_WithoutSelection_RemovesOnlyThatFace()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        tmp.WriteJpeg("A/f1.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), clusterId: 8);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), clusterId: 8);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        BoardFaceItem cursor = board.Faces[0];

        await board.RemoveCommand.ExecuteAsync(cursor);

        Assert.Equal(1, board.Clusters.Single().Count);
        Assert.Equal(1, board.Loose!.Count);
        Assert.Contains(dialogs.Toasts, toast => toast == "1 cara quitada del grupo");

        services.CloseCollection();
    }

    [Fact]
    public async Task IgnoreGroup_IgnoresEveryFaceEvenWithASelection()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        for (int i = 0; i < 3; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 9);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.Faces[0].IsSelected = true;

        await board.IgnoreGroupCommand.ExecuteAsync(null);

        Assert.Empty(services.Session!.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed)));
        Assert.Equal(3, services.Session.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Ignored)).Count);
        Assert.Contains(dialogs.Toasts, toast => toast == "Grupo ignorado: 3 caras");

        services.CloseCollection();
    }

    [Fact]
    public async Task RemoveGroup_SendsEveryFaceBackToLooseEvenWithASelection()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        for (int i = 0; i < 3; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 9);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.Faces[0].IsSelected = true;

        await board.RemoveGroupCommand.ExecuteAsync(null);

        var faces = services.Session!.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed));
        Assert.Equal(3, faces.Count);
        Assert.All(faces, face => Assert.Null(face.ClusterId));
        Assert.Contains(dialogs.Toasts, toast => toast == "Grupo quitado: 3 caras vuelven a sueltas");

        services.CloseCollection();
    }

    [Fact]
    public async Task FocusWholeGroup_OpensTheGroupWithoutSelectionSoActionsTakeItWhole()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 4; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        for (int i = 0; i < 2; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 10);
        for (int i = 2; i < 4; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 20);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.Faces[0].IsSelected = true;
        var other = board.Clusters.Single(group => group.Key == "cluster:20");

        await board.FocusWholeGroupAsync(other);
        Assert.Same(other, board.SelectedGroup);
        Assert.False(board.HasSelection);
        await board.IgnoreGroupCommand.ExecuteAsync(null);

        var ignored = services.Session!.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Ignored));
        Assert.Equal(2, ignored.Count);
        Assert.All(ignored, face => Assert.NotEqual(FacesTestSupport.PhotoId(services, "A/f0.jpg"), face.PhotoId));

        services.CloseCollection();
    }

    [Fact]
    public async Task MergeIntoGroup_RequiresSelectionAndJoinsTheChosenCluster()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 4; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        for (int i = 0; i < 2; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 10);
        for (int i = 2; i < 4; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 20);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        Assert.Equal("cluster:10", board.SelectedGroup!.Key);
        Assert.False(board.MergeIntoGroupCommand.CanExecute(null));

        board.Faces[0].IsSelected = true;
        Assert.True(board.MergeIntoGroupCommand.CanExecute(null));
        dialogs.PromptResult = "Grupo de 2 caras · 2 caras";
        await board.MergeIntoGroupCommand.ExecuteAsync(null);

        Assert.Equal(3, services.Session!.Db.Catalog.GetFaces(new FaceQuery(State: FaceState.Unconfirmed, ClusterId: 20)).Count);

        services.CloseCollection();
    }

    [Fact]
    public async Task ConfirmAllAbove_IsEnabledWithSuggestionsEvenWhenTheSelectedGroupIsACluster()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        tmp.WriteJpeg("A/f1.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), clusterId: 11);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.SelectedGroup = board.Clusters.Single();

        Assert.True(board.HasFaces);
        Assert.True(board.ConfirmAllAboveCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task Header_ShowsTheSelectionSuffixAndTheLooseHint()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f0.jpg");
        tmp.WriteJpeg("A/f1.jpg");
        tmp.WriteJpeg("A/f2.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f0.jpg"), ana, 0.9);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f1.jpg"), ana, 0.8);
        FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, "A/f2.jpg"));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        board.SelectedGroup = board.Suggestions.Single();
        Assert.Equal("2 caras", board.HeaderCount);
        Assert.Equal(string.Empty, board.HeaderSelectionSuffix);
        board.Faces[0].IsSelected = true;
        Assert.Equal(" · 1 seleccionada", board.HeaderSelectionSuffix);

        board.SelectedGroup = board.Loose;
        Assert.Equal(" · elige las de una misma persona", board.HeaderSelectionSuffix);

        services.CloseCollection();
    }

    [Fact]
    public async Task LooseFaces_KeepTheFaceIdOrderOfTheSource()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 25; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        var expected = new List<long>();
        for (int i = 0; i < 25; i++)
            expected.Add(FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg")));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.True(board.IsLoose);
        Assert.Equal(expected, board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task IgnoringTheFirstLooseFace_KeepsTheRemainingOrder()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 25; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        var expected = new List<long>();
        for (int i = 0; i < 25; i++)
            expected.Add(FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg")));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        board.Faces[0].IsSelected = true;
        await board.IgnoreCommand.ExecuteAsync(null);

        Assert.Equal(expected.Skip(1).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task SuggestionFaces_AreOrderedByScoreDescending()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 3; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        double[] scores = { 0.55, 0.92, 0.71 };
        for (int i = 0; i < scores.Length; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), ana, scores[i]);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.SelectedGroup = board.Suggestions.Single();

        Assert.Equal(new[] { 0.92, 0.71, 0.55 }, board.Faces.Select(face => face.Score!.Value).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task SuggestionFaces_WithTheSameScore_KeepTheFaceIdOrder()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 25; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        var expected = new List<long>();
        for (int i = 0; i < 25; i++)
            expected.Add(FacesTestSupport.AddFace(services,
                FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), ana, 0.80));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.SelectedGroup = board.Suggestions.Single();

        Assert.Equal(expected, board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task LooseGroup_ShowsTheRealCountAndReachesTheLastFace()
    {
        using var tmp = new TempCollection();
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long[] expected = FacesTestSupport.SeedLooseFaces(services, 1_200);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        Assert.NotNull(board.Loose);
        Assert.Equal(1_200, board.Loose!.Count);
        Assert.Equal("1200 caras", board.HeaderCount);
        Assert.Equal("Grupos sin nombre (1)", board.ClustersHeader);
        Assert.Equal(expected, board.Faces.Select(face => face.FaceId).ToArray());
        Assert.Equal(expected[^1], board.Faces[^1].FaceId);

        services.CloseCollection();
    }

    [Fact]
    public async Task IgnoringALooseFace_WithMoreThanFiveHundred_KeepsTheOrderAndTheRealCount()
    {
        using var tmp = new TempCollection();
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        long[] expected = FacesTestSupport.SeedLooseFaces(services, 1_200);

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();

        board.Faces[0].IsSelected = true;
        await board.IgnoreCommand.ExecuteAsync(null);

        Assert.Equal(expected.Skip(1).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());
        Assert.Equal(1_199, board.Loose!.Count);
        Assert.Equal("1199 caras", board.HeaderCount);

        services.CloseCollection();
    }

    private const string FaceModel = "test-model";

    private static readonly double[] ClusterAngles = { 287, 66, 238, 300, 281, 247, 102, 99, 101, 92 };

    [Fact]
    public async Task RemovingTheFirstTwoClusterFaces_KeepsTheRemainingOrder()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < ClusterAngles.Length; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        AddClusterFaces(services, 700, ClusterAngles, "A");

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        string key = board.SelectedGroup!.Key!;
        long[] before = board.Faces.Select(face => face.FaceId).ToArray();
        Assert.True(board.IsCluster);

        board.Faces[0].IsSelected = true;
        board.Faces[1].IsSelected = true;
        await board.RemoveCommand.ExecuteAsync(null);

        Assert.NotEqual(before.Skip(2).ToArray(), NaturalClusterOrder(services, key));
        Assert.Equal(before.Skip(2).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task RemovingTheFirstTwoClusterFaces_KeepsTheOrderWhenTheViewNullsTheGroup()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < ClusterAngles.Length; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        AddClusterFaces(services, 700, ClusterAngles, "A");

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        long[] before = board.Faces.Select(face => face.FaceId).ToArray();
        // Como el ListBox con SelectedItem TwoWay: al vaciar la lista empuja null al grupo elegido.
        board.Clusters.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                board.SelectedGroup = null;
        };

        board.Faces[0].IsSelected = true;
        board.Faces[1].IsSelected = true;
        await board.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(before.Skip(2).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    [Fact]
    public async Task IgnoringTheFirstClusterFace_LeavesTheSecondAsFirst()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < ClusterAngles.Length; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        AddClusterFaces(services, 700, ClusterAngles, "A");

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        string key = board.SelectedGroup!.Key!;
        long[] before = board.Faces.Select(face => face.FaceId).ToArray();

        board.Faces[0].IsSelected = true;
        await board.IgnoreCommand.ExecuteAsync(null);

        Assert.NotEqual(before[1], NaturalClusterOrder(services, key)[0]);
        Assert.Equal(before.Skip(1).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());
        Assert.Equal(before[1], board.Faces[0].FaceId);

        services.CloseCollection();
    }

    [Fact]
    public async Task ReturningToTheClusterFromAnotherGroup_UsesTheNaturalOrder()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < ClusterAngles.Length; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");
        tmp.WriteJpeg("B/f0.jpg");
        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        AddClusterFaces(services, 700, ClusterAngles, "A");
        AddClusterFaces(services, 701, new[] { 0.0 }, "B");

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        board.SelectedGroup = board.Clusters.Single(group => group.Key == "cluster:700");
        long[] before = board.Faces.Select(face => face.FaceId).ToArray();

        board.Faces[0].IsSelected = true;
        await board.IgnoreCommand.ExecuteAsync(null);
        long[] natural = NaturalClusterOrder(services, "cluster:700");
        Assert.Equal(before.Skip(1).ToArray(), board.Faces.Select(face => face.FaceId).ToArray());
        Assert.NotEqual(natural, before.Skip(1).ToArray());

        board.SelectedGroup = board.Clusters.Single(group => group.Key == "cluster:701");
        board.SelectedGroup = board.Clusters.Single(group => group.Key == "cluster:700");

        Assert.Equal(natural, board.Faces.Select(face => face.FaceId).ToArray());

        services.CloseCollection();
    }

    private static void AddClusterFaces(AppServices services, long clusterId, IReadOnlyList<double> angles, string folder)
    {
        for (int i = 0; i < angles.Count; i++)
        {
            long photoId = FacesTestSupport.PhotoId(services, $"{folder}/f{i}.jpg");
            long faceId = FacesTestSupport.AddFace(services, photoId, clusterId: clusterId);
            services.Session!.Vectors.PutFaceVector(faceId, FaceModel, Direction(angles[i]));
        }

        services.Session!.Db.Catalog.MarkAnalyzed(
            FacesTestSupport.PhotoId(services, $"{folder}/f0.jpg"), "faces", FaceModel, "hash");
    }

    private static long[] NaturalClusterOrder(AppServices services, string key)
    {
        BoardGroup group = new FaceBoard(services.Session!).Load().Single(item => item.Key == key);
        return group.Faces.Select(face => face.FaceId).ToArray();
    }

    private static float[] Direction(double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        var vector = new float[512];
        vector[0] = (float)Math.Cos(radians);
        vector[1] = (float)Math.Sin(radians);
        return vector;
    }
}
