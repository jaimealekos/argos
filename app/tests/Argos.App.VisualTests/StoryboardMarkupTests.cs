using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Revisión estática de los XAML de Argos.App: una animación sin `Storyboard.TargetProperty` solo
/// falla cuando su disparador se activa (puntero encima, selección), así que la carga de recursos no
/// la detecta y Argos se cae en uso real.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class StoryboardMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void EveryAnimationInsideAStoryboard_DeclaresItsTargetProperty()
    {
        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(FindAppSourceDirectory(), "*.xaml", SearchOption.AllDirectories))
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            foreach (XElement animation in document.Descendants()
                         .Where(e => e.Name.Namespace == Presentation && e.Name.LocalName.EndsWith("Animation", StringComparison.Ordinal))
                         .Where(e => e.Ancestors(Presentation + "Storyboard").Any()))
            {
                if (animation.Attribute("Storyboard.TargetProperty") is null)
                {
                    var line = (System.Xml.IXmlLineInfo)animation;
                    offenders.Add($"{Path.GetFileName(file)}:{line.LineNumber} {animation.Name.LocalName}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Animaciones sin Storyboard.TargetProperty: " + string.Join(", ", offenders));
    }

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
