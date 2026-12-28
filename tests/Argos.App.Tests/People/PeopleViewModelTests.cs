using System.IO;
using System.Text.Json;
using Argos.App.Tests.Common;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using System.Threading;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Settings;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.App.Tests.People;

public class PeopleViewModelTests
{
    [Fact]
    public async Task People_AreOrderedByPhotoCount_AndYearsTextIsTheRange()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        PeopleTestSupport.SeedFamily(services);

        var people = new PeopleViewModel(services);

        Assert.Equal(new[] { "Ana", "Luis" }, people.People.Select(card => card.Name));
        PersonCard ana = people.People[0];
        Assert.Equal(3, ana.PhotoCount);
        Assert.Equal("de 1980 a 1985", ana.YearsText);
        services.CloseCollection();
    }

    [Fact]
    public async Task Query_FiltersByNameWithoutAccentsOrCase()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        PeopleTestSupport.SeedFamily(services);

        var people = new PeopleViewModel(services);

        people.Query = "ana";
        Assert.Equal(new[] { "Ana" }, people.People.Select(card => card.Name));

        people.Query = "ÁNA";
        Assert.Equal(new[] { "Ana" }, people.People.Select(card => card.Name));
        services.CloseCollection();
    }

    [Fact]
    public async Task PeopleWithoutPhotos_AreListedLast_InEveryOrder()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long zoe = catalog.CreatePerson("Zoe");
        Assert.True(zoe > 0);
        long photoId = catalog.GetPhotos()[0].Id;
        PeopleTestSupport.AddFace(catalog, photoId, ana);

        var people = new PeopleViewModel(services);

        people.Order = PeopleOrder.Name;
        Assert.Equal(new[] { "Ana", "Zoe" }, people.People.Select(card => card.Name));

        people.Order = PeopleOrder.MostPhotos;
        Assert.Equal(new[] { "Ana", "Zoe" }, people.People.Select(card => card.Name));
        services.CloseCollection();
    }

    [Fact]
    public async Task UnnamedFaces_CountsFacesWithoutName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos()[0].Id;
        services.Session.Db.Catalog.InsertFace(new Argos.Core.Storage.NewFace(photoId,
            new Argos.Core.Model.NormRect(0.1, 0.1, 0.2, 0.2), null,
            Argos.Core.Model.FaceState.Unconfirmed, Argos.Core.Model.FaceSource.Detector, null));

        var people = new PeopleViewModel(services);

        Assert.Equal(1, people.UnnamedFaces);
        services.CloseCollection();
    }

    [Fact]
    public async Task UnnamedFaces_Card_IsVisibleWithOrganizeMode()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos()[0].Id;
        services.Session.Db.Catalog.InsertFace(new Argos.Core.Storage.NewFace(photoId,
            new Argos.Core.Model.NormRect(0.1, 0.1, 0.2, 0.2), null,
            Argos.Core.Model.FaceState.Unconfirmed, Argos.Core.Model.FaceSource.Detector, null));

        var people = new PeopleViewModel(services);

        Assert.True(people.ShowUnnamedFacesCard);
        Assert.Equal("1 cara sin nombre", people.UnnamedFacesText);
        var unnamed = Assert.IsType<UnnamedFacesTile>(people.Tiles[0]);
        Assert.Equal("Caras sin nombre", unnamed.Name);
        Assert.Equal("1 cara", unnamed.CountText);
        services.CloseCollection();
    }

    [Fact]
    public async Task ShowPhotosCommand_RaisesTheRequestedPerson()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        PeopleTestSupport.SeedFamily(services);

        var people = new PeopleViewModel(services);
        long? requested = null;
        people.ShowPhotosRequested += (_, id) => requested = id;
        PersonCard card = people.People[0];

        people.ShowPhotosCommand.Execute(card);

        Assert.Equal(card.PersonId, requested);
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
        var people = new PeopleViewModel(services);

        ConnectionBreaker.Close(services.Session!.Db.Catalog.Connection);
        try
        {
            await people.ReloadAsync();

            Assert.Contains(dialogs.Errors, error => error.Title == "No se pudieron mostrar las personas");
        }
        finally
        {
            services.Session!.Db.Catalog.Connection.Open();
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task LoadPortrait_WithCropAlreadyInMemory_AssignsPortraitSynchronously()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        long personId = services.Session!.Db.Catalog.CreatePerson("Ana");
        long photoId = services.Session.Db.Catalog.GetPhotos()[0].Id;
        PeopleTestSupport.AddFace(services.Session.Db.Catalog, photoId, personId);
        long faceId = services.Session.Db.Catalog.GetFaces(new FaceQuery(PhotoIds: new[] { photoId })).Single().Id;
        services.Session.Db.Catalog.SetPersonCover(personId, faceId);
        services.Session.FaceCrops.Put(faceId, SyntheticJpeg.Encode(24, 24));
        await services.Thumbs.PrefetchFaceCropsAsync(new[] { faceId }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));
        var people = new PeopleViewModel(services);
        PersonCard card = people.People.Single();
        Assert.Null(card.Portrait);

        people.LoadPortrait(card);

        Assert.NotNull(card.Portrait);
        Assert.Same(services.Thumbs.TryGetCachedFaceCrop(faceId), card.Portrait);
        services.CloseCollection();
    }

    [Fact]
    public async Task LoadPortrait_AfterChangingTheCover_UsesTheNewFaceAndCrop()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 1000, 1000);
        var services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long photoId = catalog.GetPhotos()[0].Id;
        long oldFace = catalog.InsertFace(new NewFace(photoId, new Argos.Core.Model.NormRect(0.1, 0.1, 0.2, 0.2),
            personId, Argos.Core.Model.FaceState.Confirmed, Argos.Core.Model.FaceSource.Manual, 0.9));
        long newFace = catalog.InsertFace(new NewFace(photoId, new Argos.Core.Model.NormRect(0.6, 0.1, 0.2, 0.2),
            personId, Argos.Core.Model.FaceState.Confirmed, Argos.Core.Model.FaceSource.Manual, 0.9));
        services.Session.FaceCrops.Put(oldFace, SyntheticJpeg.Encode(20, 20));
        catalog.SetPersonCover(personId, oldFace);

        var people = new PeopleViewModel(services);
        PersonCard oldCard = people.People.Single();
        people.LoadPortrait(oldCard);
        await people.WaitForPortraitAsync();
        Assert.NotNull(oldCard.Portrait);
        Assert.Equal(20, oldCard.Portrait!.PixelWidth);

        var crop = new CoverCrop(0.1, 0.1, 0.3, 0.4);
        catalog.SetPersonCover(personId, newFace, crop);
        await people.ReloadAsync();

        PersonCard card = people.People.Single();
        Assert.Equal(newFace, card.CoverFaceId);
        Assert.Equal(crop, card.CoverCrop);
        people.LoadPortrait(card);
        await people.WaitForPortraitAsync();

        Assert.NotNull(card.Portrait);
        Assert.Equal(144, card.Portrait!.PixelWidth);
        Assert.Equal(192, card.Portrait.PixelHeight);
        services.CloseCollection();
    }

    [Fact]
    public async Task LoadPortrait_UsesTheSavedCropAndFallsBackToTheFaceCropWhenRemoved()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg", 1000, 1000);
        var services = await PeopleTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        long photoId = catalog.GetPhotos()[0].Id;
        long faceId = catalog.InsertFace(new NewFace(photoId, new Argos.Core.Model.NormRect(0.1, 0.1, 0.2, 0.2),
            personId, Argos.Core.Model.FaceState.Confirmed, Argos.Core.Model.FaceSource.Manual, 0.9));
        services.Session.FaceCrops.Put(faceId, SyntheticJpeg.Encode(20, 20));
        catalog.SetPersonCover(personId, faceId, new CoverCrop(0.1, 0.1, 0.3, 0.4));

        var people = new PeopleViewModel(services);
        PersonCard card = people.People.Single();
        people.LoadPortrait(card);
        await people.WaitForPortraitAsync();

        Assert.NotNull(card.Portrait);
        Assert.Equal(144, card.Portrait!.PixelWidth);
        Assert.Equal(192, card.Portrait.PixelHeight);

        catalog.SetPersonCover(personId, faceId);
        await people.ReloadAsync();

        PersonCard fallback = people.People.Single();
        Assert.Null(fallback.CoverCrop);
        people.LoadPortrait(fallback);
        await people.WaitForPortraitAsync();

        Assert.NotNull(fallback.Portrait);
        Assert.Equal(20, fallback.Portrait!.PixelWidth);
        Assert.Equal(20, fallback.Portrait.PixelHeight);
        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnlyVersionTwoDatabase_LoadsPeopleAndTheDetailWithoutCropColumns()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/a.jpg");
        var writable = await PeopleTestSupport.OpenAsync(tmp);
        long personId = writable.Session!.Db.Catalog.CreatePerson("Ana");
        long photoId = writable.Session.Db.Catalog.GetPhotos()[0].Id;
        PeopleTestSupport.AddFace(writable.Session.Db.Catalog, photoId, personId);
        long faceId = writable.Session.Db.Catalog.GetFaces(new FaceQuery(PhotoIds: new[] { photoId })).Single().Id;
        writable.Session.Db.Catalog.SetPersonCover(personId, faceId, new CoverCrop(0.1, 0.1, 0.3, 0.4));
        writable.CloseCollection();

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(tmp.ArgosDir, "argos.db"),
        }.ToString()))
        {
            connection.Open();
            Execute(connection, "ALTER TABLE people DROP COLUMN cover_x;");
            Execute(connection, "ALTER TABLE people DROP COLUMN cover_y;");
            Execute(connection, "ALTER TABLE people DROP COLUMN cover_w;");
            Execute(connection, "ALTER TABLE people DROP COLUMN cover_h;");
            Execute(connection, "UPDATE meta SET value = '2' WHERE key = 'schema_version';");
        }

        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        Assert.True(services.Session!.ReadOnly);

        var people = new PeopleViewModel(services);
        PersonCard card = Assert.Single(people.People);
        Assert.Equal(personId, card.PersonId);
        Assert.Equal(faceId, card.CoverFaceId);
        Assert.Null(card.CoverCrop);

        var detail = new PersonDetailViewModel(services, personId);
        Assert.True(detail.Exists);
        Assert.Equal("Ana", detail.Person.Name);
        Assert.Equal(faceId, detail.SelectedCoverFaceId);
        services.CloseCollection();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
