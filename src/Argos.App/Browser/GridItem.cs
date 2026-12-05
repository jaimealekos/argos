using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Elemento del flujo de la rejilla: una foto o el lomo de un año (docs/DISENO.md §14.3.2). El
/// lomo no es una foto: no se selecciona, no entra en Ctrl+A y las flechas lo saltan.
/// </summary>
public abstract class GridItem : ObservableObject
{
    /// <summary>Ancho que ocupa en el flujo horizontal; las fotos miden el lado de la celda.</summary>
    public virtual double FlowWidth(double cellSize) => cellSize;
}
