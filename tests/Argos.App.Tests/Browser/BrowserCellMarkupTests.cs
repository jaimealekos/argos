using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Revisión estática de la plantilla de miniatura de la rejilla (docs/DISENO.md §8.2.3 y §14.6,
/// tarea 32): la celda seleccionada se reconoce solo por el fondo `SelectionFill` y el aro interior
/// de 2 px `Accent`; la casilla circular de la esquina superior izquierda ya no existe.
/// </summary>
public class BrowserCellMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CellTemplate_NoLongerDeclaresTheSelectionCheckbox()
    {
        XDocument view = LoadView();

        Assert.DoesNotContain(view.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == "Check");
    }

    [Fact]
    public void CheckboxIdleBrush_IsGoneFromTheTheme()
    {
        string[] offenders = Directory
            .EnumerateFiles(AppSourceDirectory(), "*.xaml", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("CheckIdle", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .ToArray();

        Assert.True(offenders.Length == 0, "La clave CheckIdle sigue en: " + string.Join(", ", offenders));
    }

    [Fact]
    public void SelectedCell_StillUsesTheAccentRingAndSelectionFill()
    {
        XDocument view = LoadView();

        XElement ring = ElementNamed(view, "SelectedRing");
        Assert.Equal("{DynamicResource Argos.Brush.Accent}", (string?)ring.Attribute("BorderBrush"));
        Assert.Equal("2", (string?)ring.Attribute("BorderThickness"));

        XElement background = ElementNamed(view, "SelectedBg");
        Assert.Equal("{DynamicResource Argos.Brush.SelectionFill}", (string?)background.Attribute("Background"));
    }

    [Fact]
    public void MarqueeSelection_UsesTheMarqueeBrush()
    {
        XDocument view = LoadView();

        XElement rectangle = ElementNamed(view, "SelectionRect");
        Assert.Equal("{DynamicResource Argos.Brush.Marquee}", (string?)rectangle.Attribute("Background"));
        Assert.Equal("{DynamicResource Argos.Brush.Accent}", (string?)rectangle.Attribute("BorderBrush"));
        Assert.Equal("1", (string?)rectangle.Attribute("BorderThickness"));
        Assert.DoesNotContain("#332F5D8C", File.ReadAllText(ViewPath()));
    }

    [Theory]
    [InlineData("Colors.Dark.xaml")]
    [InlineData("Colors.Light.xaml")]
    public void MarqueeBrush_IsDefinedForBothThemes(string resourceFile)
    {
        XDocument document = XDocument.Load(Path.Combine(AppSourceDirectory(), "Theme", resourceFile));

        Assert.Contains(document.Descendants(),
            e => (string?)e.Attribute(Xaml + "Key") == "Argos.Brush.Marquee");
    }

    [Fact]
    public void CellToolTip_ShowsTheDateWithTheThemeDelay()
    {
        XDocument view = LoadView();

        XElement root = view.Descendants(Presentation + "DataTemplate")
            .First(e => (string?)e.Attribute(Xaml + "Key") == "Argos.Browser.Cell")
            .Descendants(Presentation + "Grid").First();

        Assert.Equal("{Binding DateText}", (string?)root.Attribute("ToolTip"));
        Assert.Equal("{StaticResource Argos.Delay.ToolTip}",
            (string?)root.Attribute("ToolTipService.InitialShowDelay"));
    }

    [Fact]
    public void ToolTipDelay_IsDefinedAsAThousandMilliseconds()
    {
        XDocument metrics = XDocument.Load(Path.Combine(AppSourceDirectory(), "Theme", "Metrics.xaml"));

        XElement token = metrics.Descendants()
            .First(e => (string?)e.Attribute(Xaml + "Key") == "Argos.Delay.ToolTip");

        Assert.Equal("1000", token.Value.Trim());
    }

    [Fact]
    public void CoverBadge_SitsInTheTopLeftCorner()
    {
        XDocument view = LoadView();

        XElement text = view.Descendants(Presentation + "TextBlock")
            .First(e => (string?)e.Attribute("Text") == "Portada");
        XElement badge = text.Ancestors(Presentation + "Border").First();

        Assert.Equal("Left", (string?)badge.Attribute("HorizontalAlignment"));
        Assert.Equal("Top", (string?)badge.Attribute("VerticalAlignment"));
    }

    private static XElement ElementNamed(XDocument document, string name) =>
        document.Descendants().First(e => (string?)e.Attribute(Xaml + "Name") == name);

    private static XDocument LoadView() => XDocument.Load(ViewPath(), LoadOptions.SetLineInfo);

    private static string ViewPath() => Path.Combine(AppSourceDirectory(), "Browser", "PhotoWorkspace.xaml");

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
