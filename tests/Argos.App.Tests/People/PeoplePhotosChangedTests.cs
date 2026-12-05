using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.People;

/// <summary>Personas y ficha releen años y fotos al cambiar la fecha de una foto (tarea 81).</summary>
public class PeoplePhotosChangedTests
{
    [Fact]
    public async Task PeopleCards_RefreshTheirYearsWhenAPhotoChanges()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        PeopleTestSupport.SeedFamily(services);
        Catalog catalog = services.Session!.Db.Catalog;

        using var people = new PeopleViewModel(services);
        PersonCard ana = people.People.Single(card => card.Name == "Ana");
        Assert.Equal("de 1980 a 1985", ana.YearsText);

        long id = catalog.GetPhotoByPath("1985.07.07 Verano/foto-1.jpg")!.Id;
        catalog.SetTaken(new[] { id }, "1986-07-07T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await people.WaitForRefreshAsync();

        Assert.Equal("de 1980 a 1986", people.People.Single(card => card.Name == "Ana").YearsText);
        services.CloseCollection();
    }

    [Fact]
    public async Task PersonDetail_RefreshItsYearsWhenOneOfItsPhotosChanges()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-1.jpg");
        tmp.WriteJpeg("1980.05.05 Fiesta/foto-2.jpg");
        tmp.WriteJpeg("1985.07.07 Verano/foto-1.jpg");
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);
        (long ana, long _) = PeopleTestSupport.SeedFamily(services);
        Catalog catalog = services.Session!.Db.Catalog;

        using var detail = new PersonDetailViewModel(services, ana);
        await detail.ReloadAsync();
        Assert.Contains(detail.Years, bucket => bucket.Year == 1985);

        long id = catalog.GetPhotoByPath("1985.07.07 Verano/foto-1.jpg")!.Id;
        catalog.SetTaken(new[] { id }, "1986-07-07T00:00:00");
        services.RaisePhotosChanged(new[] { id });
        await detail.WaitForPhotosRefreshAsync();

        Assert.Contains(detail.Years, bucket => bucket.Year == 1986);
        Assert.DoesNotContain(detail.Years, bucket => bucket.Year == 1985);
        services.CloseCollection();
    }
}
