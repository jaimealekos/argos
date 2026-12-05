using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;

namespace Argos.App.Tests.Viewer;

/// <summary>Utilidades de las pruebas del visor.</summary>
internal static class ViewerTestSupport
{
    /// <summary>Abre una colección temporal y devuelve el estado compartido y los diálogos falsos.</summary>
    public static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenAsync(TempCollection tmp)
    {
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    /// <summary>Inserta una cara en una foto y devuelve su identificador.</summary>
    public static long AddFace(AppServices services, long photoId, FaceState state = FaceState.Unconfirmed,
        FaceSource source = FaceSource.Manual) =>
        services.Session!.Db.Catalog.InsertFace(
            new NewFace(photoId, new NormRect(0.1, 0.1, 0.2, 0.2), null, state, source, null));

    /// <summary>Espera a que se cumpla una condición, con un límite de tiempo.</summary>
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            await Task.Delay(25);
        }

        return condition();
    }
}
