using Argos.App.Common;
using Argos.App.Shell;

namespace Argos.App.Map;

/// <summary>Punto de enganche del módulo `app-mapa`: registra la pantalla Mapa.</summary>
public static class MapModule
{
    /// <summary>Registra la vista de la pestaña Mapa.</summary>
    public static void Register()
    {
        ScreenRegistry.Register(Screen.Map, services => new MapView(services));
    }
}
