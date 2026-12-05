using Argos.App.Tests.Common;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Timeline;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.People;

public class PersonDetailViewModelTests
{
    [Fact]
    public async Task Detail_ShowsYearsAndCoPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, long luis) = PeopleTestSupport.SeedFamily(services);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.True(detail.Exists);
        Assert.Equal("Ana", detail.Person.Name);
        CoPersonCard with = Assert.Single(detail.AppearsWith);
        Assert.Equal(luis, with.PersonId);
        Assert.Equal("Luis", with.Name);
        Assert.Equal(1, with.SharedPhotos);
        Assert.Equal(new[] { new YearBucket(1980, 2), new YearBucket(1985, 1) }, detail.Years);
        Assert.Equal(3, detail.PhotoIds.Count);
        services.CloseCollection();
    }

    [Fact]
    public async Task YearFilterText_FollowsTheChosenYear()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);
        // Los cambios de propiedad pueden llegar del hilo de fondo del retrato: cola segura.
        var changed = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        detail.PropertyChanged += (_, e) => changed.Enqueue(e.PropertyName);

        Assert.Equal("Todos los años", detail.YearFilterText);

        await detail.SelectYearAsync(1985);
        Assert.Equal("1985", detail.YearFilterText);
        Assert.Contains(nameof(PersonDetailViewModel.YearFilterText), changed);

        // Volver a pulsar el año ya elegido no lo quita: se sale por «Todos los años» (§3.3).
        await detail.SelectYearAsync(1985);
        Assert.Equal("1985", detail.YearFilterText);

        await detail.SelectAllYearsAsync();
        Assert.Equal("Todos los años", detail.YearFilterText);
        services.CloseCollection();
    }

    [Fact]
    public async Task AppearsWith_TogglesThePersonChipAndFiltersTogether()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, long luis) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);

        CoPersonCard with = Assert.Single(detail.AppearsWith);
        await detail.ToggleCoPersonAsync(with.PersonId);

        Assert.Contains(luis, detail.Filter.Filter.PersonIds);
        Assert.True(detail.AppearsWith[0].IsActive);
        Assert.Equal(1, detail.Grid.Cells.Count);

        await detail.ToggleCoPersonAsync(with.PersonId);

        Assert.DoesNotContain(luis, detail.Filter.Filter.PersonIds);
        Assert.False(detail.AppearsWith[0].IsActive);
        Assert.Equal(3, detail.Grid.Cells.Count);
        services.CloseCollection();
    }

    [Fact]
    public async Task Rename_ToExistingName_AsksAndMerges_AndUndoRestores()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, long luis) = PeopleTestSupport.SeedFamily(services);

        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.ConfirmResult = true;

        var detail = new PersonDetailViewModel(services, luis);
        detail.EditDetailsCommand.Execute(null);
        detail.EditName = "Ana";
        await detail.SaveDetailsAsync();

        // La confirmación ofrece fundir y abre la ventana con la otra persona elegida.
        Assert.NotEmpty(dialogs.Confirms);
        Assert.True(detail.IsMerging);
        Assert.Equal(ana, detail.MergeTarget!.Id);

        await detail.MergeWithPersonAsync(detail.MergeTarget.Id);
        Assert.Null(services.Session!.Db.Catalog.GetPerson(luis));
        Assert.False(detail.Exists);

        services.Session.Db.Undo.Undo();
        Assert.NotNull(services.Session.Db.Catalog.GetPerson(luis));
        Assert.NotNull(services.Session.Db.Catalog.GetPerson(ana));
        services.CloseCollection();
    }

    [Fact]
    public async Task DeletedPerson_IsReportedAsMissing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        services.Session!.Db.Catalog.DeletePerson(ana);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.False(detail.Exists);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WhenPersonDeletedElsewhere_RaisesMissingOnce()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);
        int missing = 0;
        detail.Missing += (_, _) => missing++;

        services.Session!.Db.Catalog.DeletePerson(ana);
        detail.Reload();
        detail.Reload();

        Assert.False(detail.Exists);
        Assert.Equal(1, missing);
        Assert.Equal("Esa persona ya no existe.", detail.MissingMessage);
        services.CloseCollection();
    }

    [Fact]
    public async Task Delete_RemovesPersonAndToastsWithUndo()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (_, long luis) = PeopleTestSupport.SeedFamily(services);
        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.ConfirmResult = true;
        var detail = new PersonDetailViewModel(services, luis);
        bool missing = false;
        detail.Missing += (_, _) => missing = true;

        await detail.DeleteCommand.ExecuteAsync(null);

        Assert.Null(services.Session!.Db.Catalog.GetPerson(luis));
        Assert.False(detail.Exists);
        Assert.True(missing);
        Assert.Contains(dialogs.ToastDetails, toast => toast.ActionText == "Deshacer");
        services.Session.Db.Undo.Undo();
        Assert.NotNull(services.Session.Db.Catalog.GetPerson(luis));
        services.CloseCollection();
    }

    [Fact]
    public async Task CannotEdit_WhenOrganizeModeOff_RenameDoesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (_, long luis) = PeopleTestSupport.SeedFamily(services);
        services.UpdateSettings(settings => settings with { OrganizeMode = false });

        var detail = new PersonDetailViewModel(services, luis);
        detail.EditName = "Otro nombre";
        Assert.False(await detail.SaveDetailsAsync());

        Assert.False(detail.CanEdit);
        Assert.Equal("Luis", services.Session!.Db.Catalog.GetPerson(luis)!.Name);
        services.CloseCollection();
    }

    [Fact]
    public async Task Rows_StartWithAllYearsAndPutUndatedInsideTheList()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        tmp.WriteJpeg("Sin fecha/sin-fecha.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        PeopleTestSupport.AddFace(services.Session!.Db.Catalog,
            services.Session.Db.Catalog.GetPhotoByPath("Sin fecha/sin-fecha.jpg")!.Id, ana);
        var detail = new PersonDetailViewModel(services, ana);
        await detail.ReloadAsync();

        Assert.Equal("Todos los años", detail.Rows[0].DecadeText);
        Assert.True(detail.Rows[0].IsSelected);
        Assert.Equal(4, detail.Rows[0].Count);
        Assert.Contains(detail.Rows, row => row.Kind == TimelineRowKind.Year && row.Year == 1980);
        Assert.Contains(detail.Rows, row => row.Kind == TimelineRowKind.Year && row.Year == 1985);
        Assert.Equal(TimelineRowKind.Undated, detail.Rows[^1].Kind);
        services.CloseCollection();
    }

    [Fact]
    public async Task SelectYear_FiltersTheGridAndTheHeader()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);
        await detail.ReloadAsync();

        await detail.SelectYearAsync(1985);

        Assert.False(detail.AllYearsSelected);
        Assert.Equal(1985, detail.SelectedYear);
        Assert.Equal(1, detail.Grid.Cells.Count);
        Assert.Equal("1 foto en 1985", detail.HeaderSubtitle);
        Assert.Equal(1, detail.Grid.Selection.Count);

        await detail.SelectRowCommand.ExecuteAsync(detail.Rows[0]);

        Assert.True(detail.AllYearsSelected);
        Assert.Equal(3, detail.Grid.Cells.Count);
        Assert.Equal("3 fotos", detail.HeaderSubtitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task ViewerRequested_OpensThePressedPhotoWithTheGridSequence()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, _) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);
        NavigationWiring.Attach(detail, services.Navigation);
        await detail.ReloadAsync();
        ViewerNavigation? request = null;
        services.Navigation.ViewerRequested += (_, value) => request = value;

        detail.Grid.SelectSingle(detail.Grid.Cells[2]);
        detail.Grid.OpenViewerCommand.Execute(null);

        Assert.NotNull(request);
        Assert.Equal(detail.Grid.Cells[2].PhotoId, request!.PhotoIds[request.StartIndex]);
        services.CloseCollection();
    }

    [Fact]
    public async Task ValidateEdit_UsesTheLiteralMessagesOfTheDesign()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        var detail = new PersonDetailViewModel(services, ana);
        detail.EditName = string.Empty;
        detail.EditBirthYear = "19a1";
        detail.EditDeathYear = "1900";

        PersonEditValidation validation = detail.ValidateEdit();

        Assert.Equal("Escribe un nombre.", validation.NameError);
        Assert.Equal("Escribe el año con cuatro cifras, por ejemplo 1931.", validation.BirthError);
        Assert.True(detail.HasEditErrors);
        services.CloseCollection();
    }

    [Fact]
    public async Task Merge_OpensTheTargetPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, long luis) = PeopleTestSupport.SeedFamily(services);
        var detail = new PersonDetailViewModel(services, ana);
        long? merged = null;
        detail.Merged += (_, id) => merged = id;

        await detail.MergeWithPersonAsync(luis);

        Assert.False(detail.Exists);
        Assert.Equal(luis, merged);
        Assert.Null(services.Session!.Db.Catalog.GetPerson(ana));
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WhenTheQueryFails_ShowsAVisibleMessage()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        var detail = new PersonDetailViewModel(services, ana);

        ConnectionBreaker.Close(services.Session!.Db.Catalog.Connection);
        try
        {
            await detail.ReloadAsync();

            Assert.Contains(dialogs.Errors, error => error.Title == "No puedo mostrar la persona");
        }
        finally
        {
            services.Session!.Db.Catalog.Connection.Open();
            services.CloseCollection();
        }
    }
}
