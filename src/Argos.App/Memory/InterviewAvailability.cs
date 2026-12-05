using Argos.App.Shell;

namespace Argos.App.Memory;

/// <summary>
/// Regla única del botón Entrevista: solo se puede empezar donde hay una foto a la que asociar
/// la grabación (docs/modulos/notas-pantalla.md §6). Con el visor abierto siempre hay foto.
/// </summary>
public static class InterviewAvailability
{
    /// <summary>Indica si la pantalla activa permite empezar una entrevista.</summary>
    public static bool CanStart(Screen? screen, bool viewerOpen, bool personDetailOpen)
    {
        if (viewerOpen)
            return true;

        return screen switch
        {
            Screen.Browser or Screen.Timeline => true,
            Screen.People => personDetailOpen,
            _ => false,
        };
    }
}
