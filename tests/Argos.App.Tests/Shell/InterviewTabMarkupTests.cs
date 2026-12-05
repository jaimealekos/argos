using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Tarea 120: el botón «Entrevista» de la barra superior es el conmutador de grabación, no una
/// ventana; los accesos de la foto y del visor llaman al mismo controlador.
/// </summary>
public class InterviewTabMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Memory = "clr-namespace:Argos.App.Memory";

    [Fact]
    public void TabRow_AfterMap_HasDividerAndInterviewButton()
    {
        XDocument view = XDocument.Load(Path.Combine(AppSourceDirectory(), "Shell", "MainWindow.xaml"));

        XElement map = Assert.Single(view.Descendants(),
            e => (string?)e.Attribute(Xaml + "Name") == "TabMap");
        // La pestaña Negativos (tarea 116) se intercala solo en colecciones de negativos; el
        // divisor y el botón de Entrevista siguen siendo los siguientes elementos fijos.
        List<XElement> after = map.ElementsAfterSelf()
            .Where(e => (string?)e.Attribute(Xaml + "Name") != "TabNegatives")
            .ToList();

        Assert.True(after.Count >= 2, "Tras la pestaña Mapa faltan el divisor y el botón.");

        XElement divider = after[0];
        Assert.Equal(Presentation + "Border", divider.Name);
        Assert.Equal("1", (string?)divider.Attribute("Width"));

        XElement button = after[1];
        Assert.Equal(Memory + "InterviewButton", button.Name);
        Assert.Equal("{Binding Interview}", (string?)button.Attribute("DataContext"));
    }

    [Fact]
    public void Shell_NoLongerOpensTheOldInterviewWindow()
    {
        string shell = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Shell", "ShellViewModel.cs"));
        string window = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Shell", "MainWindow.xaml.cs"));

        Assert.DoesNotContain("OpenInterviewCommand", shell);
        Assert.DoesNotContain("InterviewRequested", shell);
        Assert.DoesNotContain("InterviewRequested", window);
        Assert.False(File.Exists(Path.Combine(AppSourceDirectory(), "Memory", "InterviewWindow.xaml")));
        Assert.False(File.Exists(Path.Combine(AppSourceDirectory(), "Memory", "InterviewViewModel.cs")));
    }

    [Fact]
    public void PhotoAndViewerMenus_ToggleTheSameRecorder()
    {
        string browser = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Browser", "PhotoWorkspace.xaml.cs"));
        string viewer = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Viewer", "ViewerWindow.xaml.cs"));

        Assert.Contains("Header = \"Entrevista\"", browser);
        Assert.Contains("Interview.ToggleAsync()", browser);
        Assert.Contains("Header = \"Entrevista\"", viewer);
        Assert.Contains("Interview.ToggleAsync()", viewer);
    }

    [Fact]
    public void ShortcutHelp_ListsCtrlR()
    {
        string window = File.ReadAllText(Path.Combine(AppSourceDirectory(), "Shell", "MainWindow.xaml.cs"));
        Assert.Contains("Ctrl+R", window);
        Assert.Contains("Grabar / parar la entrevista", window);
    }

    /// <summary>Sube desde la carpeta de salida de las pruebas hasta `src/Argos.App`.</summary>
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
