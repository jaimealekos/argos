using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Argos.App.Common;

/// <summary>
/// Abre un menú anclado a un botón (docs/DISENO.md §7.11): se coloca debajo del botón, alineado con
/// su borde izquierdo gracias a la compensación de sombra del estilo, y al cerrarse devuelve el foco
/// al botón para no dejarlo perdido (Esc incluido).
/// </summary>
public static class ButtonMenu
{
    /// <summary>Devuelve el foco de teclado al objetivo del menú; instancia única para no acumular
    /// manejadores cuando el mismo menú (p. ej. uno declarado en XAML) se reabre muchas veces.</summary>
    private static readonly RoutedEventHandler RestoreFocus = static (sender, _) =>
    {
        if (sender is ContextMenu { PlacementTarget: IInputElement target })
            Keyboard.Focus(target);
    };

    /// <summary>Ancla el menú bajo el botón, lo abre y devuelve el foco al botón al cerrar.</summary>
    public static void Open(ContextMenu menu, Button button)
    {
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.RemoveHandler(ContextMenu.ClosedEvent, RestoreFocus);
        menu.AddHandler(ContextMenu.ClosedEvent, RestoreFocus);
        menu.IsOpen = true;
    }
}
