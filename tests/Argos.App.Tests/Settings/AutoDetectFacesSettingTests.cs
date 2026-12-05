using System.IO;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Settings;

/// <summary>Tarea 111: el ajuste «Detectar caras automáticamente» viene encendido y se persiste.</summary>
public class AutoDetectFacesSettingTests
{
    [Fact]
    public void AutoDetectFaces_IsEnabledByDefaultAndSurvivesSaveAndLoad()
    {
        string path = Path.Combine(Path.GetTempPath(), "argos-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new AppSettingsStore(path);
            Assert.True(store.Load().AutoDetectFaces);

            store.Save(store.Load() with { AutoDetectFaces = false });

            Assert.False(new AppSettingsStore(path).Load().AutoDetectFaces);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
