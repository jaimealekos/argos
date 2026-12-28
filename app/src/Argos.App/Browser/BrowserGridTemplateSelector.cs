using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Browser;

/// <summary>
/// Elige la plantilla de cada elemento de la rejilla: la celda de
/// miniatura para las fotos, el lomo para los años y el lomo fino para los meses.
/// </summary>
public sealed class BrowserGridTemplateSelector : DataTemplateSelector
{
    /// <summary>Plantilla de la celda de miniatura.</summary>
    public DataTemplate? CellTemplate { get; set; }

    /// <summary>Plantilla del lomo de año.</summary>
    public DataTemplate? SpineTemplate { get; set; }

    /// <summary>Plantilla del lomo de mes.</summary>
    public DataTemplate? MonthSpineTemplate { get; set; }

    /// <inheritdoc />
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
    {
        YearSpineCell => SpineTemplate,
        MonthSpineCell => MonthSpineTemplate,
        _ => CellTemplate,
    };
}
