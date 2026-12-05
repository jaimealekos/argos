using System.Windows.Controls;

namespace Argos.App.Browser;

/// <summary>
/// Lomo de año de la rejilla (docs/DISENO.md §14.3.4): columna estrecha con el año en vertical. Sus
/// medidas y su texto los da el propio elemento de datos (<see cref="YearSpine"/>); el control solo
/// los pinta.
/// </summary>
public partial class YearSpine : UserControl
{
    /// <summary>Crea el lomo.</summary>
    public YearSpine() => InitializeComponent();
}
