using System.IO;
using System.Text.Json;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Settings;

namespace Argos.App.Tests.Browser;

/// <summary>Utilidades compartidas por las pruebas del navegador.</summary>
internal static class BrowserTestSupport
{
    /// <summary>Abre una colección temporal y devuelve el estado compartido.</summary>
    public static async Task<AppServices> OpenAsync(TempCollection tmp)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        return services;
    }

    /// <summary>
    /// Abre una colección temporal en solo lectura: primero la abre y cierra en escritura para
    /// escanear las fotos y, después, coloca un bloqueo ajeno reciente que fuerza el modo lectura.
    /// </summary>
    public static async Task<AppServices> OpenReadOnlyAsync(TempCollection tmp)
    {
        var writable = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await writable.OpenCollectionAsync(tmp.Root);
        writable.CloseCollection();

        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        return services;
    }

    /// <summary>Crea la colección del criterio de aceptación: 3 + 2 + 2 fotos en tres carpetas.</summary>
    public static void WriteStandardCollection(TempCollection tmp)
    {
        tmp.WriteJpeg("1989.08.11 Playa/foto-2.jpg");
        tmp.WriteJpeg("1989.08.11 Playa/foto-10.jpg");
        tmp.WriteJpeg("1989.08.11 Playa/foto-1.jpg");
        tmp.WriteJpeg("1992.02.00 Nieve/nieve-1.jpg");
        tmp.WriteJpeg("1992.02.00 Nieve/nieve-2.jpg");
        tmp.WriteJpeg("Caja 2/ROL-010/caja-1.jpg");
        tmp.WriteJpeg("Caja 2/ROL-010/caja-2.jpg");
    }
}
