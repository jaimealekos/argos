using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.People;

/// <summary>Utilidades compartidas por las pruebas de Personas y Línea temporal.</summary>
internal static class PeopleTestSupport
{
    /// <summary>Abre una colección temporal y devuelve el estado compartido.</summary>
    public static async Task<AppServices> OpenAsync(TempCollection tmp)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        return services;
    }

    /// <summary>
    /// Colección del criterio: Ana aparece en 2 fotos de 1980 y en 1 de 1985; Luis comparte
    /// esa foto de 1985 con ella.
    /// </summary>
    public static (long Ana, long Luis) SeedFamily(AppServices services)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        long ana = catalog.CreatePerson("Ana");
        long luis = catalog.CreatePerson("Luis");

        long foto1980a = Photo(catalog, "1980.05.05 Fiesta/foto-1.jpg");
        long foto1980b = Photo(catalog, "1980.05.05 Fiesta/foto-2.jpg");
        long foto1985 = Photo(catalog, "1985.07.07 Verano/foto-1.jpg");

        AddFace(catalog, foto1980a, ana);
        AddFace(catalog, foto1980b, ana);
        AddFace(catalog, foto1985, ana);
        AddFace(catalog, foto1985, luis);
        return (ana, luis);
    }

    /// <summary>Colección del criterio de la línea temporal: 1979, 1980, dos de 1988 y una sin fecha.</summary>
    public static void WriteTimelineCollection(TempCollection tmp)
    {
        tmp.WriteJpeg("1979.03.03 Uno/1979-a.jpg");
        tmp.WriteJpeg("1980.04.04 Dos/1980-a.jpg");
        tmp.WriteJpeg("1988.06.06 Tres/1988-a.jpg");
        tmp.WriteJpeg("1988.06.06 Tres/1988-b.jpg");
        tmp.WriteJpeg("Sin fecha/sin-fecha.jpg");
    }

    /// <summary>Cara confirmada de una persona en una foto.</summary>
    public static void AddFace(Catalog catalog, long photoId, long personId)
    {
        catalog.InsertFace(new NewFace(photoId, new NormRect(0.1, 0.1, 0.2, 0.2), personId,
            FaceState.Confirmed, FaceSource.Manual, 0.9));
    }

    private static long Photo(Catalog catalog, string relPath)
    {
        Photo? photo = catalog.GetPhotoByPath(relPath);
        Assert.NotNull(photo);
        return photo!.Id;
    }
}
