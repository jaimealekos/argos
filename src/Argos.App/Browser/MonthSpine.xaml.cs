using System.Windows.Controls;

namespace Argos.App.Browser;

/// <summary>
/// Lomo de mes de la rejilla (docs/DISENO.md §15.7): columna más fina que el lomo de año con
/// «MM.AAAA» apilado. Sus medidas y su texto los da el elemento de datos
/// (<see cref="MonthSpineCell"/>); el control solo los pinta.
/// </summary>
public partial class MonthSpine : UserControl
{
    /// <summary>Crea el lomo de mes.</summary>
    public MonthSpine() => InitializeComponent();
}
