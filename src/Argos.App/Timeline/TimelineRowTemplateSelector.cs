using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Timeline;

/// <summary>
/// Elige la plantilla de cada fila de la columna de años según su tipo
/// (docs/diseno-grafico/tarea-38-linea-temporal.md §5.6).
/// </summary>
public sealed class TimelineRowTemplateSelector : DataTemplateSelector
{
    /// <summary>Plantilla de un año con fotos.</summary>
    public DataTemplate? YearTemplate { get; set; }

    /// <summary>Plantilla de una cabecera de década.</summary>
    public DataTemplate? DecadeTemplate { get; set; }

    /// <summary>Plantilla de un año sin fotos.</summary>
    public DataTemplate? EmptyYearTemplate { get; set; }

    /// <summary>Plantilla de un hueco plegado.</summary>
    public DataTemplate? GapTemplate { get; set; }

    /// <summary>Plantilla de una década sin fotos.</summary>
    public DataTemplate? EmptyDecadeTemplate { get; set; }

    /// <inheritdoc />
    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) => item switch
    {
        TimelineRow { Kind: TimelineRowKind.Year } => YearTemplate,
        TimelineRow { Kind: TimelineRowKind.Decade } => DecadeTemplate,
        TimelineRow { Kind: TimelineRowKind.EmptyYear } => EmptyYearTemplate,
        TimelineRow { Kind: TimelineRowKind.Gap } => GapTemplate,
        TimelineRow { Kind: TimelineRowKind.EmptyDecade } => EmptyDecadeTemplate,
        _ => YearTemplate,
    };
}
