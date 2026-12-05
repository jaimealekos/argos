using System.Reflection;
using Argos.App.Memory;
using Argos.App.Settings;
using Argos.App.Shell;
using Argos.Core.Collections;
using Xunit;

namespace Argos.App.Tests.Base;

/// <summary>
/// Tarea 102: Argos ya no ofrece ni ejecuta la importación de digiKam. Los tres puntos de entrada,
/// el asistente y el importador de Core desaparecen de las interfaces públicas.
/// </summary>
public class DigiKamRemovalTests
{
    [Fact]
    public void AppServices_NoOffersDigiKamImport()
    {
        Type services = typeof(AppServices);

        Assert.Null(services.GetEvent("DigiKamImportRequested"));
        Assert.Null(services.GetMethod("RequestDigiKamImport"));
        Assert.Null(services.GetField("DigiKamImportedSetting", BindingFlags.NonPublic | BindingFlags.Static));
        Assert.Null(services.GetField("DigiKamDeclinedSetting", BindingFlags.NonPublic | BindingFlags.Static));
    }

    [Fact]
    public void Settings_NoImportCommand()
    {
        Assert.Null(typeof(SettingsViewModel).GetProperty("ImportFromDigiKamCommand"));
        Assert.Null(typeof(MainWindow).GetMethod("ImportFromDigiKam", BindingFlags.NonPublic | BindingFlags.Instance));
    }

    [Fact]
    public void MemoryModule_NoImportWizard()
    {
        Assert.Null(typeof(MemoryModule).GetMethod("OpenImportWizard"));
        Assert.Null(typeof(MemoryModule).Assembly.GetType("Argos.App.Memory.ImportWizard"));
        Assert.Null(typeof(MemoryModule).Assembly.GetType("Argos.App.Memory.ImportWizardViewModel"));
    }

    [Fact]
    public void Core_NoDigiKamImporter()
    {
        Assembly core = typeof(CollectionProbe).Assembly;

        Assert.Null(typeof(CollectionProbe).GetMethod("FindDigiKamDatabase"));
        Assert.Null(core.GetType("Argos.Core.Import.DigiKamImporter"));
        Assert.Null(core.GetType("Argos.Core.Import.DigiKamReader"));
        Assert.Null(core.GetType("Argos.Core.Import.ImportReport"));
    }
}
