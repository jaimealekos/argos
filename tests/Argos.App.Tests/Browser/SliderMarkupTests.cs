using System.IO;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Revisión estática de los deslizadores de la aplicación (docs/tareas.md, tarea 78): un clic en
/// cualquier punto de la barra lleva el rectángulo a ese punto, sin tener que arrastrarlo.
/// </summary>
public class SliderMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void EverySlider_MovesTheThumbToTheClickedPoint()
    {
        var offenders = new List<string>();
        int sliders = 0;
        foreach (string file in Directory.EnumerateFiles(AppSourceDirectory(), "*.xaml", SearchOption.AllDirectories))
        {
            XDocument document = XDocument.Load(file, LoadOptions.SetLineInfo);
            foreach (XElement slider in document.Descendants(Presentation + "Slider"))
            {
                sliders++;
                if ((string?)slider.Attribute("IsMoveToPointEnabled") != "True")
                    offenders.Add($"{Path.GetFileName(file)}:{((IXmlLineInfo)slider).LineNumber}");
            }
        }

        Assert.True(sliders > 0, "No se encontró ningún Slider en el XAML de la aplicación.");
        Assert.True(offenders.Count == 0,
            "Estos deslizadores no llevan IsMoveToPointEnabled=\"True\": " + string.Join(", ", offenders));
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
