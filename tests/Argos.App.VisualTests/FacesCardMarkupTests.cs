using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 88: revisión estática de la tarjeta de cara (`Argos.Faces.Card`). La insignia y el
/// atenuado viven en disparadores que solo se activan con caras seleccionadas, así que se comprueba
/// el marcado sin componer la vista.
/// </summary>
public class FacesCardMarkupTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void Card_SelectedFace_ShowsThickerRingAndCheckBadge()
    {
        XElement card = FindCardTemplate();

        XElement ring = FindNamed(card, "SelectedRing");
        Assert.Equal("4", ring.Attribute("BorderThickness")?.Value);

        XElement badge = FindNamed(card, "SelectedBadge");
        Assert.Equal("22", badge.Attribute("Width")?.Value);
        Assert.Equal("22", badge.Attribute("Height")?.Value);
        Assert.Equal("0,6,6,0", badge.Attribute("Margin")?.Value);
        Assert.Equal("2", badge.Attribute("BorderThickness")?.Value);
        Assert.Equal("{DynamicResource Argos.Brush.Accent}", badge.Attribute("Background")?.Value);
        Assert.Equal("{DynamicResource Argos.Brush.Overlay.Ring}", badge.Attribute("BorderBrush")?.Value);
        Assert.Equal("False", badge.Attribute("IsHitTestVisible")?.Value);

        XElement glyph = Assert.Single(badge.Descendants(Presentation + "TextBlock"));
        Assert.Equal("\uE73E", glyph.Attribute("Text")?.Value);
        Assert.Equal("{StaticResource Argos.Font.Icons}", glyph.Attribute("FontFamily")?.Value);
        Assert.Equal("12", glyph.Attribute("FontSize")?.Value);
        Assert.Equal("{DynamicResource Argos.Brush.OnAccent}", glyph.Attribute("Foreground")?.Value);

        Assert.Equal("1", AnimationTo(badge, "IsSelected", "EnterActions"));
        Assert.Equal("0", AnimationTo(badge, "IsSelected", "ExitActions"));
    }

    [Fact]
    public void Card_UnselectedFace_IsDimmedOnlyWhileThereIsSelection()
    {
        XElement card = FindCardTemplate();
        XElement crop = FindNamed(card, "CropHost");

        XElement trigger = Assert.Single(crop.Descendants(Presentation + "MultiDataTrigger"));
        var conditions = trigger.Descendants(Presentation + "Condition")
            .Select(c => (Binding: c.Attribute("Binding")?.Value, Value: c.Attribute("Value")?.Value))
            .ToList();
        Assert.Contains(conditions, c => c.Binding == "{Binding IsSelected}" && c.Value == "False");
        Assert.Contains(conditions, c => c.Binding ==
            "{Binding DataContext.HasSelection, RelativeSource={RelativeSource AncestorType=faces:FacesView}}"
            && c.Value == "True");
        Assert.Equal("0.75", AnimationTo(crop, "HasSelection", "EnterActions"));
        Assert.Equal("1", AnimationTo(crop, "HasSelection", "ExitActions"));
    }

    [Fact]
    public void Card_Animations_OnlyFadeOpacity()
    {
        XElement card = FindCardTemplate();
        var animations = card.Descendants()
            .Where(e => e.Name.Namespace == Presentation && e.Name.LocalName.EndsWith("Animation", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(animations);
        Assert.All(animations, animation =>
        {
            Assert.Equal("DoubleAnimation", animation.Name.LocalName);
            Assert.Equal("Opacity", animation.Attribute("Storyboard.TargetProperty")?.Value);
        });
    }

    /// <summary>Busca la plantilla de la tarjeta en el XAML de la vista de caras.</summary>
    private static XElement FindCardTemplate()
    {
        XDocument document = XDocument.Load(Path.Combine(AppSourceDirectory(), "Faces", "FacesView.xaml"));
        return Assert.Single(document.Descendants(Presentation + "DataTemplate"),
            e => e.Attribute(Xaml + "Key")?.Value == "Argos.Faces.Card");
    }

    private static XElement FindNamed(XElement root, string name) =>
        Assert.Single(root.Descendants(), e => e.Attribute(Xaml + "Name")?.Value == name);

    /// <summary>Valor `To` de la animación del disparador indicado, localizado por su enlace.</summary>
    private static string? AnimationTo(XElement root, string bindingFragment, string actions)
    {
        XElement trigger = Assert.Single(root.Descendants(), e =>
            (e.Name == Presentation + "DataTrigger" || e.Name == Presentation + "MultiDataTrigger")
            && (e.Attribute("Binding")?.Value.Contains(bindingFragment) == true
                || e.Descendants(Presentation + "Condition")
                    .Any(c => c.Attribute("Binding")?.Value.Contains(bindingFragment) == true)));
        XElement animations = Assert.Single(trigger.Descendants(),
            e => e.Name.LocalName == $"{trigger.Name.LocalName}.{actions}");
        return Assert.Single(animations.Descendants(Presentation + "DoubleAnimation"))
            .Attribute("To")?.Value;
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
