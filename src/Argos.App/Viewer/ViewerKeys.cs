using System.Windows;
using System.Windows.Input;

namespace Argos.App.Viewer;

/// <summary>Acción que dispara una tecla en el visor.</summary>
internal enum ViewerKeyAction
{
    None,
    Previous,
    Next,
    First,
    Last,
    Close,
    ConfirmFace,
    ToggleFaces,
    ToggleStrip,
    ToggleInfo,
    NameFace,
    DeleteFace,
    Undo,
    Redo,
    ZoomIn,
    ZoomOut,
    ZoomFit,
}

/// <summary>
/// Traduce una tecla a la acción del visor sin depender de la ventana, para poder probar los
/// atajos (docs/modulos/app-visor.md). En un cuadro de texto solo Escape sale del visor: flechas,
/// Intro y el resto de teclas pertenecen al cuadro.
/// </summary>
internal static class ViewerKeys
{
    /// <summary>Decide qué hace la tecla pulsada.</summary>
    /// <param name="key">Tecla pulsada.</param>
    /// <param name="faceSelected">Hay una cara seleccionada; entonces Intro la confirma.</param>
    /// <param name="inTextBox">El foco del teclado está en un cuadro de texto.</param>
    /// <param name="control">Ctrl está pulsado.</param>
    public static ViewerKeyAction Resolve(Key key, bool faceSelected, bool inTextBox, bool control = false)
    {
        if (inTextBox && key != Key.Escape)
            return ViewerKeyAction.None;

        return key switch
        {
            Key.Left => ViewerKeyAction.Previous,
            Key.Right or Key.Space => ViewerKeyAction.Next,
            Key.Home => ViewerKeyAction.First,
            Key.End => ViewerKeyAction.Last,
            Key.Escape => ViewerKeyAction.Close,
            Key.Enter => faceSelected ? ViewerKeyAction.ConfirmFace : ViewerKeyAction.Close,
            Key.F => ViewerKeyAction.ToggleFaces,
            Key.T => ViewerKeyAction.ToggleStrip,
            Key.I => ViewerKeyAction.ToggleInfo,
            Key.N => ViewerKeyAction.NameFace,
            Key.Delete => ViewerKeyAction.DeleteFace,
            Key.Z when control => ViewerKeyAction.Undo,
            Key.Y when control => ViewerKeyAction.Redo,
            Key.OemPlus or Key.Add => ViewerKeyAction.ZoomIn,
            Key.OemMinus or Key.Subtract => ViewerKeyAction.ZoomOut,
            Key.D0 or Key.NumPad0 => ViewerKeyAction.ZoomFit,
            _ => ViewerKeyAction.None,
        };
    }

    /// <summary>
    /// Decide si el visor debe devolver el foco del teclado al lienzo (tarea 150). Las placas de
    /// anterior y siguiente y la tira de miniaturas se ocultan solas; si el clic les había dado el
    /// foco, WPF lo deja en ningún elemento y la ventana deja de recibir las flechas.
    /// </summary>
    /// <param name="windowActive">La ventana del visor es la activa.</param>
    /// <param name="focused">Elemento con el foco del teclado, o null.</param>
    public static bool ShouldReclaimFocus(bool windowActive, IInputElement? focused) =>
        windowActive && focused is null;

    /// <summary>
    /// Dice si la tecla es de la lista de notas de audio y no del visor (tarea 152): con el foco en
    /// la lista, Supr borra notas y Ctrl+A las selecciona todas; Esc reduce a una la selección
    /// múltiple y, con una sola nota, cierra el visor como siempre. Flechas y demás atajos siguen
    /// siendo del visor (tarea 150).
    /// </summary>
    /// <param name="key">Tecla pulsada.</param>
    /// <param name="control">Ctrl está pulsado.</param>
    /// <param name="inNotesList">El foco del teclado está dentro de la lista de notas.</param>
    /// <param name="selectedNotes">Notas seleccionadas en la lista.</param>
    public static bool BelongsToNotesList(Key key, bool control, bool inNotesList, int selectedNotes)
    {
        if (!inNotesList)
            return false;
        return key == Key.Delete
            || (key == Key.A && control)
            || (key == Key.Escape && selectedNotes > 1);
    }
}
