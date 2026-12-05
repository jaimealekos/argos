using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;

namespace Argos.App.Tests.Integration;

/// <summary>Apoyo común de las pruebas de integración: colección temporal abierta.</summary>
internal static class NavigationTestSupport
{
    /// <summary>Crea una colección temporal con los JPEG indicados y la abre.</summary>
    public static async Task<(TempCollection Temp, AppServices Services)> OpenAsync(params string[] photos)
    {
        var temp = new TempCollection();
        foreach (string photo in photos)
            temp.WriteJpeg(photo);

        var services = new AppServices(new AppSettingsStore(temp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(temp.Root);
        return (temp, services);
    }
}
