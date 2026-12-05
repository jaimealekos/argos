using System.IO;
using System.Xml.Linq;
using Argos.App.Negatives;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Negatives;

/// <summary>Tarea 116: la pestaña Negativos va después de Mapa y solo se ve en colecciones de negativos.</summary>
public class NegativesTabTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void TabNegatives_ComesAfterMapAndBeforeTheInterviewDivider()
    {
        XDocument view = XDocument.Load(Path.Combine(AppSourceDirectory(), "Shell", "MainWindow.xaml"));

        XElement map = Assert.Single(view.Descendants(),
            e => (string?)e.Attribute(Xaml + "Name") == "TabMap");
        XElement negatives = map.ElementsAfterSelf().First();

        Assert.Equal(Presentation + "RadioButton", negatives.Name);
        Assert.Equal("TabNegatives", (string?)negatives.Attribute(Xaml + "Name"));
        Assert.Equal("Negativos", (string?)negatives.Attribute("Content"));
        Assert.Equal("\uE8B2", (string?)negatives.Attribute("Tag"));
        Assert.Equal("{Binding IsNegativesCollection, Converter={StaticResource Argos.BoolToVisibility}}",
            (string?)negatives.Attribute("Visibility"));
        Assert.Equal("{x:Static shell:Screen.Negatives}", (string?)negatives.Attribute("CommandParameter"));

        List<XElement> after = negatives.ElementsAfterSelf().ToList();
        Assert.Equal(Presentation + "Border", after[0].Name);
        Assert.Equal("1", (string?)after[0].Attribute("Width"));
    }

    [Fact]
    public void EachCollectionHasItsOwnWebViewOrigin()
    {
        string first = NegativesView.HostFor(@"C:\fotos\pelicula");
        string second = NegativesView.HostFor(@"C:\fotos\otra");

        Assert.NotEqual(first, second);
        Assert.EndsWith(".almendros.argos", first, StringComparison.Ordinal);
        Assert.Matches("^c[0-9a-f]{8}\\.almendros\\.argos$", first);
        Assert.Equal(first, NegativesView.HostFor(@"C:\FOTOS\PELICULA"));
    }

    [Fact]
    public void NavigationIsLimitedToTheCollectionHost()
    {
        const string host = "c0123abcd.almendros.argos";

        Assert.True(NegativesView.IsAllowedNavigation($"https://{host}/index.html", host));
        Assert.True(NegativesView.IsAllowedNavigation("about:blank", host));
        Assert.False(NegativesView.IsAllowedNavigation("https://example.com", host));
        Assert.False(NegativesView.IsAllowedNavigation($"http://{host}/index.html", host));
        Assert.False(NegativesView.IsAllowedNavigation("file:///C:/Windows/notepad.exe", host));
    }

    [Fact]
    public void ExportedTextIsUtf8WithoutBom()
    {
        string path = Path.Combine(Path.GetTempPath(), "argos-negativos-export-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            NegativesView.WriteExportedText(path, "café");

            byte[] bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Equal("café", File.ReadAllText(path, System.Text.Encoding.UTF8));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void TheViewUsesTheActivationHookAndDoesNotReleaseItselfOnUnload()
    {
        Assert.True(typeof(IScreenActivation).IsAssignableFrom(typeof(NegativesView)));

        string source = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Negatives", "NegativesView.xaml.cs"));
        Assert.DoesNotContain("Unloaded +=", source);
        Assert.DoesNotContain("MessageBox.Show", source);
        Assert.Contains("Dialogs.ShowInfo", source);
        Assert.Contains("NavigationStarting +=", source);
        Assert.Contains("NewWindowRequested +=", source);
    }

    private static string AppSourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "src", "Argos.App");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException(
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}; ejecuta las pruebas dentro del repositorio.");
    }
}
