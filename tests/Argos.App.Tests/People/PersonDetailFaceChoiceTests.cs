using System.Windows.Media.Imaging;
using Argos.App.Home;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.People;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.People;

/// <summary>
/// Selector «Cambiar retrato» de la ficha de persona (docs/DISENO.md §8.4): todas las caras
/// confirmadas con rectángulo válido, orden por calidad o fecha, variedad por carpeta en la
/// primera página, sugeridas sin confirmar cuando hay pocas confirmadas y paginado de 48.
/// </summary>
public class PersonDetailFaceChoiceTests
{
    [Fact]
    public async Task CoverChoices_PutCurrentFirst_ThenByPhotoDate()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg");
        tmp.WriteJpeg("1990.01.01 Nueva/b.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photoOld = PhotoId(services, "1970.01.01 Vieja/a.jpg");
        long photoNew = PhotoId(services, "1990.01.01 Nueva/b.jpg");

        long faceOld = AddFaceWithCrop(services, photoOld, ana, x: 0.1);
        long faceNew1 = AddFaceWithCrop(services, photoNew, ana, x: 0.1);
        long faceNew2 = AddFaceWithCrop(services, photoNew, ana, x: 0.5);
        services.Session.Db.Catalog.SetPersonCover(ana, faceNew1);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(3, detail.FaceChoices.Count);
        Assert.Equal(faceNew1, detail.FaceChoices[0].FaceId);
        Assert.True(detail.FaceChoices[0].IsCurrent);
        Assert.Equal("Cara de b.jpg, enero de 1990, retrato actual", detail.FaceChoices[0].AccessibleName);
        Assert.Equal(new[] { faceNew1, faceOld, faceNew2 }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());
        Assert.False(detail.FaceChoices[1].IsCurrent);
        Assert.Equal("a.jpg · enero de 1970", detail.FaceChoices[1].ToolTip);
        Assert.Equal("Cara de a.jpg, enero de 1970", detail.FaceChoices[1].AccessibleName);
        Assert.Equal("1970", detail.FaceChoices[1].Caption);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_PutUndatedFacesLast()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg");
        tmp.WriteJpeg("Sin fecha/c.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long dated = AddFaceWithCrop(services, PhotoId(services, "1970.01.01 Vieja/a.jpg"), ana, x: 0.1);
        long undated = AddFaceWithCrop(services, PhotoId(services, "Sin fecha/c.jpg"), ana, x: 0.1);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(new[] { dated, undated }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());
        Assert.Equal("c.jpg · Sin fecha", detail.FaceChoices[1].ToolTip);
        Assert.Null(detail.FaceChoices[1].Caption);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_WithoutAnyFace_IsEmpty()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Empty(detail.FaceChoices);
        Assert.False(detail.HasFaceChoices);
        Assert.Contains("Todavía no hay caras de Ana.", detail.NoFaceChoicesMessage);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_IncludeFacesWithoutCrop()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");

        long withCrop = AddFaceWithCrop(services, photo, ana, x: 0.1);
        long withoutCrop = AddFace(services, photo, ana, x: 0.4);
        long withCrop2 = AddFaceWithCrop(services, photo, ana, x: 0.6);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(3, detail.FaceChoices.Count);
        Assert.Contains(detail.FaceChoices, choice => choice.FaceId == withoutCrop);
        Assert.Contains(detail.FaceChoices, choice => choice.FaceId == withCrop);
        Assert.Contains(detail.FaceChoices, choice => choice.FaceId == withCrop2);
        Assert.Contains("3 caras", detail.CoverChooserSubtitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_IncludeAllConfirmedAndPaginateWithoutCrops()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        for (int i = 0; i < 50; i++)
            AddFace(services, photo, ana, x: 0.02 + i * 0.015);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(48, detail.FaceChoices.Count);
        Assert.True(detail.HasMoreFaces);
        Assert.Contains("50 caras", detail.CoverChooserSubtitle);

        detail.ShowMoreFacesCommand.Execute(null);

        Assert.Equal(50, detail.FaceChoices.Count);
        Assert.False(detail.HasMoreFaces);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_Paginate48AtATime()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        for (int i = 0; i < 100; i++)
            AddFaceWithCrop(services, photo, ana, x: i * 0.004);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(48, detail.FaceChoices.Count);
        Assert.True(detail.HasMoreFaces);
        Assert.Equal("Ver 48 más (quedan 52)", detail.ShowMoreText);

        detail.ShowMoreFacesCommand.Execute(null);

        Assert.Equal(96, detail.FaceChoices.Count);
        Assert.True(detail.HasMoreFaces);
        Assert.Equal("Ver las 4 que quedan", detail.ShowMoreText);

        detail.ShowMoreFacesCommand.Execute(null);

        Assert.Equal(100, detail.FaceChoices.Count);
        Assert.False(detail.HasMoreFaces);
        Assert.Null(detail.ShowMoreText);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_OrderByQualityPutsLargerFacesFirst()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1985.07.07 Verano/a.jpg", 1000, 800);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1985.07.07 Verano/a.jpg");

        // El retrato actual (la cara que Argos elige sola) va siempre primero; las demás por calidad.
        long reference = AddFace(services, photo, ana, x: 0.05, size: 0.40, detScore: 0.50);
        long small = AddFace(services, photo, ana, x: 0.55, size: 0.12);
        long big = AddFace(services, photo, ana, x: 0.68, size: 0.30);
        services.Session.Db.Catalog.SetPersonCover(ana, reference);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(new[] { reference, big, small }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());
        Assert.True(detail.FaceChoices[0].IsCurrent);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_PutTooSmallFacesLast()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1985.07.07 Verano/a.jpg", 1000, 800);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1985.07.07 Verano/a.jpg");

        long reference = AddFace(services, photo, ana, x: 0.05, size: 0.40, detScore: 0.50);
        long medium = AddFace(services, photo, ana, x: 0.55, size: 0.20, detScore: 0.10);
        long tiny = AddFace(services, photo, ana, x: 0.85, size: 0.05, detScore: 0.99);
        services.Session.Db.Catalog.SetPersonCover(ana, reference);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(new[] { reference, medium, tiny }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_OrderByDateModeIsChronological()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg", 1000, 800);
        tmp.WriteJpeg("1995.02.02 Nueva/b.jpg", 1000, 800);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long oldPhoto = PhotoId(services, "1970.01.01 Vieja/a.jpg");
        long newPhoto = PhotoId(services, "1995.02.02 Nueva/b.jpg");

        long oldFace = AddFace(services, oldPhoto, ana, x: 0.05, size: 0.12);
        long newFace = AddFace(services, newPhoto, ana, x: 0.55, size: 0.40);
        long reference = AddFace(services, oldPhoto, ana, x: 0.05, size: 0.40, detScore: 0.50);
        services.Session.Db.Catalog.SetPersonCover(ana, reference);

        var detail = new PersonDetailViewModel(services, ana);
        Assert.True(detail.IsQualityOrder);
        Assert.Equal(new[] { reference, newFace, oldFace }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());

        detail.IsDateOrder = true;

        Assert.True(detail.IsDateOrder);
        Assert.Equal(new[] { reference, oldFace, newFace }, detail.FaceChoices.Select(choice => choice.FaceId).ToArray());
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_FirstPageKeepsAtMostThreeFacesPerFolder()
    {
        using var tmp = new TempCollection();
        const int folders = 20;
        const int perFolder = 5;
        for (int i = 0; i < folders; i++)
            tmp.WriteJpeg($"{2000 + i:D4}.01.01 Carpeta{i:D2}/foto.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");

        var folderByFace = new Dictionary<long, string>();
        for (int i = 0; i < folders; i++)
        {
            long photo = PhotoId(services, $"{2000 + i:D4}.01.01 Carpeta{i:D2}/foto.jpg");
            for (int j = 0; j < perFolder; j++)
                folderByFace[AddFace(services, photo, ana, x: 0.1 + j * 0.1)] = $"Carpeta{i:D2}";
        }

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Equal(48, detail.FaceChoices.Count);
        var perFolderCount = detail.FaceChoices
            .GroupBy(choice => folderByFace[choice.FaceId])
            .Select(group => group.Count());
        Assert.All(perFolderCount, count =>
            Assert.True(count <= 3, $"Una carpeta aporta {count} caras a la primera página."));
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_SkipFacesWithInvalidRect()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");

        long valid = AddFace(services, photo, ana, x: 0.1);
        long invalid = catalog.InsertFace(new NewFace(photo, new NormRect(0.5, 0.5, 0, 0), ana,
            FaceState.Confirmed, FaceSource.Manual, 0.9));

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Contains(detail.FaceChoices, choice => choice.FaceId == valid);
        Assert.DoesNotContain(detail.FaceChoices, choice => choice.FaceId == invalid);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_OfferHighConfidenceSuggestionsWhenFewConfirmed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        AddFace(services, photo, ana, x: 0.1);
        AddFace(services, photo, ana, x: 0.3);
        long good = AddSuggestion(services, photo, ana, score: 0.90, x: 0.6);
        long weak = AddSuggestion(services, photo, ana, score: 0.30, x: 0.8);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.Contains(detail.FaceChoices, choice => choice.FaceId == good);
        Assert.DoesNotContain(detail.FaceChoices, choice => choice.FaceId == weak);
        FaceChoice suggested = detail.FaceChoices.Single(choice => choice.FaceId == good);
        Assert.True(suggested.IsUnconfirmed);
        Assert.Equal("1980 · sin confirmar", suggested.Caption);
        Assert.Contains("sin confirmar", suggested.AccessibleName);
        Assert.Contains("3 caras", detail.CoverChooserSubtitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task CoverChoices_DoNotOfferSuggestionsWithEnoughConfirmed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        for (int i = 0; i < PersonDetailViewModel.MinimumConfirmedFaces; i++)
            AddFace(services, photo, ana, x: 0.01 + i * 0.06, size: 0.05);
        AddSuggestion(services, photo, ana, score: 0.90, x: 0.70);

        var detail = new PersonDetailViewModel(services, ana);

        Assert.DoesNotContain(detail.FaceChoices, choice => choice.IsUnconfirmed);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_MarksNewFaceAsCurrent()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg");
        tmp.WriteJpeg("1990.01.01 Nueva/b.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photoOld = PhotoId(services, "1970.01.01 Vieja/a.jpg");
        long photoNew = PhotoId(services, "1990.01.01 Nueva/b.jpg");
        long faceOld = AddFaceWithCrop(services, photoOld, ana, x: 0.1);
        long faceNew = AddFaceWithCrop(services, photoNew, ana, x: 0.1);
        services.Session.Db.Catalog.SetPersonCover(ana, faceOld);

        var detail = new PersonDetailViewModel(services, ana);
        Assert.Equal(faceOld, detail.FaceChoices[0].FaceId);
        Assert.True(detail.FaceChoices[0].IsCurrent);
        ((FakeDialogService)services.Dialogs).CropToReturn = new CoverCrop(0.1, 0.1, 0.3, 0.4);

        await detail.SetCoverCommand.ExecuteAsync(faceNew);

        Assert.Equal(faceNew, detail.SelectedCoverFaceId);
        Assert.Equal(faceNew, detail.FaceChoices[0].FaceId);
        Assert.True(detail.FaceChoices[0].IsCurrent);
        Assert.False(detail.FaceChoices[1].IsCurrent);
        Assert.Equal(faceNew, services.Session.Db.Catalog.GetPerson(ana)!.CoverFaceId);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_ConfirmsSuggestedFaceAndSetsCover()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        AddFace(services, photo, ana, x: 0.1);
        long suggested = AddSuggestion(services, photo, ana, score: 0.90, x: 0.6);

        var detail = new PersonDetailViewModel(services, ana);
        ((FakeDialogService)services.Dialogs).CropToReturn = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        await detail.SetCoverCommand.ExecuteAsync(suggested);

        Face face = services.Session.Db.Catalog.GetFace(suggested)!;
        Assert.Equal(FaceState.Confirmed, face.State);
        Assert.Equal(ana, face.PersonId);
        Assert.Equal(suggested, services.Session.Db.Catalog.GetPerson(ana)!.CoverFaceId);
        Assert.Equal(suggested, detail.FaceChoices[0].FaceId);
        Assert.True(detail.FaceChoices[0].IsCurrent);
        Assert.False(detail.FaceChoices[0].IsUnconfirmed);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_UndoRestoresSuggestedFaceAndPreviousPortrait()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        long previous = AddFace(services, photo, ana, x: 0.1);
        catalog.SetPersonCover(ana, previous);
        long suggested = AddSuggestion(services, photo, ana, score: 0.90, x: 0.6);

        var detail = new PersonDetailViewModel(services, ana);
        ((FakeDialogService)services.Dialogs).CropToReturn = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        await detail.SetCoverCommand.ExecuteAsync(suggested);
        Assert.Equal(suggested, catalog.GetPerson(ana)!.CoverFaceId);
        Assert.Equal(FaceState.Confirmed, catalog.GetFace(suggested)!.State);

        // Un solo deshacer (el grupo) revierte confirmar la cara y el retrato anterior.
        services.Session.Db.Undo.Undo();

        Face after = catalog.GetFace(suggested)!;
        Assert.Equal(FaceState.Unconfirmed, after.State);
        Assert.Null(after.PersonId);
        Assert.Equal(previous, catalog.GetPerson(ana)!.CoverFaceId);
        services.CloseCollection();
    }

    [Fact]
    public async Task Portrait_ChangesAfterChoosingAnotherFace_WithoutReopening()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg", 1000, 1000);
        tmp.WriteJpeg("1990.01.01 Nueva/b.jpg", 1000, 1000);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photoOld = PhotoId(services, "1970.01.01 Vieja/a.jpg");
        long photoNew = PhotoId(services, "1990.01.01 Nueva/b.jpg");
        long faceOld = AddFaceWithCrop(services, photoOld, ana, x: 0.1);
        long faceNew = AddFaceWithCrop(services, photoNew, ana, x: 0.1);
        catalog.SetPersonCover(ana, faceOld);

        var detail = new PersonDetailViewModel(services, ana);
        await detail.WaitForPortraitAsync();
        BitmapSource? before = detail.Portrait;
        Assert.NotNull(before);
        Assert.Equal(20, before.PixelWidth);

        ((FakeDialogService)services.Dialogs).CropToReturn = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        await detail.SetCoverCommand.ExecuteAsync(faceNew);
        await detail.WaitForPortraitAsync();

        Assert.NotNull(detail.Portrait);
        Assert.NotSame(before, detail.Portrait);
        Assert.Equal(144, detail.Portrait!.PixelWidth);
        Assert.Equal(192, detail.Portrait.PixelHeight);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WhenTheCoverChanges_KeepsThePreviousPortraitUntilTheNewOneArrives()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1970.01.01 Vieja/a.jpg", 1000, 1000);
        tmp.WriteJpeg("1990.01.01 Nueva/b.jpg", 1000, 1000);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photoOld = PhotoId(services, "1970.01.01 Vieja/a.jpg");
        long photoNew = PhotoId(services, "1990.01.01 Nueva/b.jpg");
        long faceOld = AddFaceWithCrop(services, photoOld, ana, x: 0.1);
        long faceNew = AddFaceWithCrop(services, photoNew, ana, x: 0.1);
        services.Session.FaceCrops.Put(faceOld, SyntheticJpeg.Encode(20, 20));
        catalog.SetPersonCover(ana, faceOld);

        var detail = new PersonDetailViewModel(services, ana);
        await detail.WaitForPortraitAsync();
        BitmapSource before = detail.Portrait!;
        Assert.NotNull(before);

        catalog.SetPersonCover(ana, faceNew, new CoverCrop(0.1, 0.1, 0.3, 0.4));
        detail.Reload();

        Assert.Same(before, detail.Portrait);

        await detail.WaitForPortraitAsync();
        Assert.NotSame(before, detail.Portrait);
        Assert.Equal(144, detail.Portrait!.PixelWidth);
        Assert.Equal(192, detail.Portrait.PixelHeight);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_InReadOnly_DoesNotOpenTheCropDialog()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        AppServices writable = await PeopleTestSupport.OpenAsync(tmp);
        long ana = writable.Session!.Db.Catalog.CreatePerson("Ana");
        long face = AddFaceWithCrop(writable, PhotoId(writable, "1980.05.05 Fiesta/a.jpg"), ana, x: 0.1);
        var crop = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        writable.Session.Db.Catalog.SetPersonCover(ana, face, crop);
        writable.CloseCollection();

        AppServices services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);
        Assert.True(services.Session!.ReadOnly);
        var dialogs = (FakeDialogService)services.Dialogs;
        var detail = new PersonDetailViewModel(services, ana);

        await detail.SetCoverCommand.ExecuteAsync(face);

        Assert.Empty(dialogs.CropRequests);
        Assert.Equal(face, services.Session.Db.Catalog.GetPerson(ana)?.CoverFaceId);
        Assert.Equal(crop, services.Session.Db.Catalog.GetPersonCoverCrop(ana));
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_RequestsThePortraitAspectWithTheCurrentFaceCropAsStart()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 1000, 800);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long face = AddFaceWithCrop(services, PhotoId(services, "1980.05.05 Fiesta/a.jpg"), ana, x: 0.2);

        var detail = new PersonDetailViewModel(services, ana);
        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.CropToReturn = null;

        await detail.SetCoverCommand.ExecuteAsync(face);

        var request = Assert.Single(dialogs.CropRequests);
        Assert.Equal(HomeCover.PortraitAspect(), request.Aspect, 9);
        CoverCrop expected = PortraitCrop.FromFace(
            catalog.GetFace(face)!.Rect, 1000, 800, HomeCover.PortraitAspect());
        Assert.Equal(expected, request.Initial);
        services.CloseCollection();
    }

    [Fact]
    public async Task SetCover_SavesTheChosenCropAndCancelLeavesThePortraitAsItWas()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 400, 400);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        long previous = AddFaceWithCrop(services, photo, ana, x: 0.1);
        long other = AddFaceWithCrop(services, photo, ana, x: 0.6);
        var previousCrop = new CoverCrop(0, 0, 0.3, 0.4);
        catalog.SetPersonCover(ana, previous, previousCrop);

        var detail = new PersonDetailViewModel(services, ana);
        var dialogs = (FakeDialogService)services.Dialogs;
        var chosen = new CoverCrop(0.1, 0.1, 0.3, 0.4);

        dialogs.CropToReturn = null;
        await detail.SetCoverCommand.ExecuteAsync(other);
        Assert.Equal(previous, catalog.GetPerson(ana)!.CoverFaceId);
        Assert.Equal(previousCrop, catalog.GetPersonCoverCrop(ana));
        Assert.Equal(previous, detail.SelectedCoverFaceId);

        dialogs.CropToReturn = chosen;
        await detail.SetCoverCommand.ExecuteAsync(other);
        Assert.Equal(other, catalog.GetPerson(ana)!.CoverFaceId);
        Assert.Equal(chosen, catalog.GetPersonCoverCrop(ana));
        services.CloseCollection();
    }

    [Fact]
    public async Task Undo_RestoresThePreviousFaceAndCrop()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 400, 400);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long photo = PhotoId(services, "1980.05.05 Fiesta/a.jpg");
        long previous = AddFaceWithCrop(services, photo, ana, x: 0.1);
        long other = AddFaceWithCrop(services, photo, ana, x: 0.6);
        var previousCrop = new CoverCrop(0, 0, 0.3, 0.4);
        catalog.SetPersonCover(ana, previous, previousCrop);

        var detail = new PersonDetailViewModel(services, ana);
        ((FakeDialogService)services.Dialogs).CropToReturn = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        await detail.SetCoverCommand.ExecuteAsync(other);
        Assert.Equal(other, catalog.GetPerson(ana)!.CoverFaceId);

        services.Session.Db.Undo.Undo();

        Assert.Equal(previous, catalog.GetPerson(ana)!.CoverFaceId);
        Assert.Equal(previousCrop, catalog.GetPersonCoverCrop(ana));
        services.CloseCollection();
    }

    [Fact]
    public async Task Portrait_UsesTheSavedCropAndFallsBackToTheFaceCropWhenRemoved()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 1000, 1000);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long face = AddFaceWithCrop(services, PhotoId(services, "1980.05.05 Fiesta/a.jpg"), ana, x: 0.1);
        catalog.SetPersonCover(ana, face, new CoverCrop(0.1, 0.1, 0.3, 0.4));

        var detail = new PersonDetailViewModel(services, ana);
        await detail.WaitForPortraitAsync();

        Assert.NotNull(detail.Portrait);
        Assert.Equal(144, detail.Portrait!.PixelWidth);
        Assert.Equal(192, detail.Portrait.PixelHeight);

        catalog.SetPersonCover(ana, face);
        detail.Reload();
        await detail.WaitForPortraitAsync();

        Assert.NotNull(detail.Portrait);
        Assert.Equal(20, detail.Portrait!.PixelWidth);
        Assert.Equal(20, detail.Portrait.PixelHeight);
        services.CloseCollection();
    }

    private static long PhotoId(AppServices services, string relative)
    {
        Photo? photo = services.Session!.Db.Catalog.GetPhotoByPath(relative);
        Assert.NotNull(photo);
        return photo!.Id;
    }

    private static long AddFaceWithCrop(AppServices services, long photoId, long personId, double x)
    {
        long faceId = AddFace(services, photoId, personId, x);
        services.Session!.FaceCrops.Put(faceId, SyntheticJpeg.Encode(20, 20));
        return faceId;
    }

    private static long AddFace(AppServices services, long photoId, long personId, double x,
        double size = 0.2, double? detScore = 0.9)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        return catalog.InsertFace(new NewFace(photoId, new NormRect(x, 0.1, size, size), personId,
            FaceState.Confirmed, FaceSource.Manual, detScore));
    }

    private static long AddSuggestion(AppServices services, long photoId, long personId, double score, double x)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        long faceId = catalog.InsertFace(new NewFace(photoId, new NormRect(x, 0.1, 0.2, 0.2), null,
            FaceState.Unconfirmed, FaceSource.Detector, 0.9));
        catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, personId, score) });
        return faceId;
    }
}
