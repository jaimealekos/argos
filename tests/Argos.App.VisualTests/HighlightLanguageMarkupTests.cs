using System.Globalization;
using System.IO;
using System.Windows;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 25: el lenguaje de resalte de la aplicación es rectangular (docs/DISENO.md §14.1). Estas
/// pruebas recorren los XAML de Argos.App y comprueban que no queda ninguna píldora (radio 999 o el
/// token `Argos.Radius.Pill`) ni anillo de foco circular; que cada `<Ellipse>` que queda es un objeto
/// redondo de verdad de §14.1.7 y está admitido por su `x:Name`; y que todo `CornerRadius` es un
/// token o un valor de la escala de §4.4, salvo las excepciones redondas de §14.1.7.
/// </summary>
public class HighlightLanguageMarkupTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Radios de la escala de docs/DISENO.md §4.4, en valor y en token.</summary>
    private static readonly HashSet<string> AllowedLiteralRadii = new() { "0", "1.5", "2", "4", "8", "12" };

    private static readonly HashSet<string> AllowedRadiusTokens = new()
    {
        "Argos.Radius.Indicator", "Argos.Radius.Nested", "Argos.Radius.Small",
        "Argos.Radius.Control", "Argos.Radius.Overlay", "Argos.Radius.Card",
        "Argos.Years.BarRadius",
        "Argos.Radius.FaceCursorOuter", "Argos.Radius.FaceCursorInner", // anillo del cursor de Caras, por fuera del recorte de 8 (tarea-64 §3.9)
    };

    /// <summary>Estilos cuyos radios son derivados documentados (§4.7 foco = radio + 3; §14.1.5 segmentado = 3).</summary>
    private static readonly string[] DerivedRadiusStyleKeys = { "Argos.FocusVisual", "Argos.Segment", "Argos.Segmented.Compact" };

    /// <summary>Objetos redondos de verdad admitidos, por fichero + `x:Name` (§14.1.7).</summary>
    private static readonly HashSet<string> AllowedEllipses = new()
    {
        "PhotoWorkspace.xaml#ColorDot",       // punto de color de etiqueta
        "PreviewPane.xaml#BusyRing",          // anillo de progreso
        "PersonLeftPane.xaml#CompanionPortraitBack", "PersonLeftPane.xaml#CompanionPortrait", // retrato redondo de 32 de «Aparece con» (tarea-57)
        "MergePersonDialog.xaml#MergePortraitBack", // retrato redondo de 32 del diálogo de fundir (tarea-57)
        // Puntos de color de la fila de filtros (tarea 39 §4.3: siguen siendo círculos de etiqueta).
        "FilterBar.xaml#ColorDotRed", "FilterBar.xaml#ColorDotOrange", "FilterBar.xaml#ColorDotYellow",
        "FilterBar.xaml#ColorDotGreen", "FilterBar.xaml#ColorDotBlue", "FilterBar.xaml#ColorDotMagenta",
        "FilterBar.xaml#ColorDotGray", "FilterBar.xaml#ColorDotBlack", "FilterBar.xaml#ColorDotWhite",
        // Punto del color de estado de un carrete (negativos, propuestas 23, 27-29): es un punto de color como el de etiqueta.
        "BrowserLeftPane.xaml#RollStatusDot", "PhotoWorkspace.xaml#RollPillDot", "PhotoWorkspace.xaml#NegativeStatusDot",
        "SearchBox.xaml#RollStatusDot",
        "AudioStrip.xaml#UnlistenedDot", // punto ámbar de nota sin escuchar (notas de audio §7)
        "AudioStrip.xaml#RecordingNowDot", // piloto rojo de «Grabando ahora» (notas de audio §6)
        "MainWindow.xaml#CassetteReelLeft", "MainWindow.xaml#CassetteReelRight", // bobinas del icono de casete (notas-pantalla §1)
    };

    /// <summary>Radios redondos de verdad admitidos, por fichero + valor (§14.1.7).</summary>
    private static readonly Dictionary<string, string> AllowedRoundRadii = new()
    {
        ["FacesView.xaml"] = "20",       // retrato de 40 de la lista de la mesa de caras
    };

    [Fact]
    public void NoPillRadiusOrCircularFocusRemainsInAnyXaml()
    {
        var offenders = new List<string>();
        foreach (string file in AppXamlFiles())
        {
            string text = File.ReadAllText(file);
            if (text.Contains("CornerRadius=\"999\"", StringComparison.Ordinal))
                offenders.Add($"{Path.GetFileName(file)}: CornerRadius=\"999\"");
            if (text.Contains("Argos.Radius.Pill", StringComparison.Ordinal))
                offenders.Add($"{Path.GetFileName(file)}: Argos.Radius.Pill");
            if (text.Contains("Argos.FocusVisual.Circle", StringComparison.Ordinal))
                offenders.Add($"{Path.GetFileName(file)}: Argos.FocusVisual.Circle");
        }

        Assert.True(offenders.Count == 0,
            "Restos de píldora o de foco circular: " + string.Join(", ", offenders));
    }

    [Fact]
    public void EveryEllipseIsANamedAllowedRoundObject()
    {
        var offenders = new List<string>();
        foreach (string file in AppXamlFiles())
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            foreach (XElement ellipse in document.Descendants().Where(e => e.Name.LocalName == "Ellipse"))
            {
                string name = ellipse.Attribute(Xaml + "Name")?.Value ?? "(sin x:Name)";
                if (!AllowedEllipses.Contains($"{Path.GetFileName(file)}#{name}"))
                    offenders.Add($"{Path.GetFileName(file)}#{name}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Círculos fuera de §14.1.7 o sin x:Name que los identifique: " + string.Join(", ", offenders));
    }

    [Fact]
    public void EveryCornerRadiusIsATokenOrAScaleValue()
    {
        var offenders = new List<string>();
        foreach (string file in AppXamlFiles())
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            foreach (XElement element in document.Descendants())
            {
                if (element.Name.LocalName == "Setter"
                    && element.Attribute("Property")?.Value is string property
                    && (property == "CornerRadius" || property.EndsWith(".CornerRadius", StringComparison.Ordinal)))
                {
                    CheckRadius(file, element, "Value", offenders);
                }

                if (element.Attribute("CornerRadius") is { } attribute)
                    CheckRadius(file, element, attribute.Value, offenders);
            }
        }

        Assert.True(offenders.Count == 0,
            "CornerRadius fuera de §4.4 (§14.1.7 es lo único redondo): " + string.Join(", ", offenders));
    }

    private static void CheckRadius(string file, XElement element, string attributeName, List<string> offenders)
    {
        string value = attributeName == "Value"
            ? element.Attribute("Value")?.Value ?? string.Empty
            : attributeName;

        if (value.StartsWith("{StaticResource ", StringComparison.Ordinal))
        {
            string key = value["{StaticResource ".Length..].TrimEnd('}');
            if (!AllowedRadiusTokens.Contains(key))
                offenders.Add($"{Path.GetFileName(file)}: {key}");
            return;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return; // no es un radio literal reconocible; lo cubren otras pruebas

        if (IsInsideDerivedRadiusStyle(element))
            return;

        if (AllowedRoundRadii.TryGetValue(Path.GetFileName(file), out string? round) && value == round)
            return;

        if (!AllowedLiteralRadii.Contains(value))
            offenders.Add($"{Path.GetFileName(file)}: CornerRadius=\"{value}\"");
    }

    private static bool IsInsideDerivedRadiusStyle(XElement element)
    {
        foreach (XElement ancestor in element.AncestorsAndSelf())
        {
            if (ancestor.Name.LocalName != "Style")
                continue;
            string? key = ancestor.Attribute(Xaml + "Key")?.Value;
            if (key is not null && DerivedRadiusStyleKeys.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
                return true;
        }

        return false;
    }

    private static IEnumerable<string> AppXamlFiles() =>
        Directory.EnumerateFiles(FindAppSourceDirectory(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>Sube desde la carpeta de salida de las pruebas hasta `src/Argos.App`.</summary>
    private static string FindAppSourceDirectory()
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

/// <summary>
/// Los tokens y estilos que sostienen el lenguaje de resalte de §14.1 existen en los recursos de la
/// aplicación, y los que se retiran (`Radius.Pill`, `FocusVisual.Circle`) ya no están.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class HighlightLanguageResourceTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public HighlightLanguageResourceTests(VisualTestHost host) => _host = host;

    [Fact]
    public void HighlightStylesExist_AndRetiredTokensAreGone()
    {
        _host.Run(() =>
        {
            Application app = _host.App;
            foreach (string key in new[]
            {
                "Argos.Radius.Indicator", "Argos.Radius.Nested",
                "Argos.Badge", "Argos.Badge.Large",
                "Argos.FocusVisual.Cell", "Argos.FocusVisual.Inset", "Argos.Chip.Remove",
            })
            {
                Assert.NotNull(app.Resources[key]);
            }

            Assert.Null(app.Resources["Argos.Radius.Pill"]);
            Assert.Null(app.Resources["Argos.FocusVisual.Circle"]);
        });
    }
}
