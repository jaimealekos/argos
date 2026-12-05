using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Revisión estática del conmutador de caras y de la capa de caras de la vista previa
/// (docs/DISENO.md §14.5, tarea 30): botón a la izquierda de «Más acciones» y `FaceOverlay`
/// en solo lectura sobre cada celda del mosaico.
/// </summary>
public class PreviewFacesMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void FacesToggle_SitsLeftOfTheMoreButton()
    {
        XDocument view = XDocument.Load(ViewPath("PhotoWorkspace.xaml"));

        XElement panel = view.Descendants(Presentation + "StackPanel")
            .First(e => (string?)e.Attribute(Xaml + "Name") == "HeaderButtons");
        XElement[] children = panel.Elements().ToArray();

        int faces = IndexOfNamed(children, "PreviewFacesButton");
        int more = IndexOfNamed(children, "PreviewMoreButton");

        Assert.True(more > 0, "No se encontró «Más acciones» después del conmutador de caras.");
        Assert.Equal(more - 1, faces);
    }

    [Fact]
    public void FacesToggle_UsesTheViewerGlyphTooltipAndAccessibilityName()
    {
        XDocument view = XDocument.Load(ViewPath("PhotoWorkspace.xaml"));

        XElement button = Named(view, "PreviewFacesButton");

        Assert.Equal("ToggleButton", button.Name.LocalName);
        Assert.Equal("\uE8D4", (string?)button.Attribute("Content"));
        Assert.Equal("Caras (F)", (string?)button.Attribute("ToolTip"));
        Assert.Equal("Mostrar caras", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.Equal("{StaticResource Argos.Button.IconToggle}", (string?)button.Attribute("Style"));
        Assert.Equal("{Binding Preview.ShowFaces, Mode=TwoWay}", (string?)button.Attribute("IsChecked"));
        Assert.Equal("{Binding Preview.CanToggleFaces}", (string?)button.Attribute("IsEnabled"));
    }

    [Fact]
    public void PreviewTile_CarriesAReadOnlyFaceOverlay()
    {
        XDocument pane = XDocument.Load(ViewPath("PreviewPane.xaml"));

        XElement? overlay = pane.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "FaceOverlay");

        Assert.NotNull(overlay);
        Assert.Equal("False", (string?)overlay.Attribute("CanEdit"));
        Assert.Equal("False", (string?)overlay.Attribute("IsHitTestVisible"));
        Assert.Equal("{Binding Faces}", (string?)overlay.Attribute("Faces"));
        Assert.Equal("{Binding ImageRect}", (string?)overlay.Attribute("ImageRect"));
        Assert.Contains("ShowFaces", (string?)overlay.Attribute("ShowFaces"));
    }

    [Fact]
    public void IconToggleStyle_IsDefinedForBothThemes()
    {
        XDocument controls = XDocument.Load(Path.Combine(AppSourceDirectory(), "Theme", "Controls.xaml"));

        XElement style = controls.Descendants(Presentation + "Style")
            .First(e => (string?)e.Attribute(Xaml + "Key") == "Argos.Button.IconToggle");

        Assert.Equal("ToggleButton", (string?)style.Attribute("TargetType"));
    }

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().First(e => (string?)e.Attribute(Xaml + "Name") == name);

    private static int IndexOfNamed(XElement[] elements, string name)
    {
        for (int index = 0; index < elements.Length; index++)
        {
            if ((string?)elements[index].Attribute(Xaml + "Name") == name)
                return index;
        }

        return -1;
    }

    private static string ViewPath(string file) => Path.Combine(AppSourceDirectory(), "Browser", file);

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
