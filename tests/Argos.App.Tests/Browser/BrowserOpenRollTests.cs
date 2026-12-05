using Argos.App.Browser;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Doble clic en una carpeta: solo lleva a Negativos si la colección es de negativos (tarea 128).</summary>
public class BrowserOpenRollTests
{
    [Fact]
    public async Task OpenRollOfFolder_InNormalCollection_ReturnsFalseSoTreeKeepsExpanding()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);

        Assert.Null(services.Negatives);
        Assert.False(browser.OpenRollOfFolder("2001"));
        Assert.False(browser.OpenRollOfFolder(string.Empty));
    }
}
