using Argos.App.Common;
using Argos.App.Shell;

namespace Argos.App.Faces;

/// <summary>Punto de enganche del módulo `app-caras`: registra la pantalla Caras.</summary>
public static class FacesModule
{
    /// <summary>Registra la vista de la pantalla Caras.</summary>
    public static void Register() =>
        ScreenRegistry.Register(Screen.Faces, services => new FacesView(services));
}
