using Argos.App.Common;
using Argos.App.Shell;

namespace Argos.App.AudioNotes;

/// <summary>Punto de enganche del módulo `notas-pantalla`: registra la pantalla Notas de audio.</summary>
public static class AudioNotesModule
{
    /// <summary>Registra la vista de la pantalla Notas de audio.</summary>
    public static void Register() =>
        ScreenRegistry.Register(Screen.AudioNotes, services => new AudioNotesView(services));
}
