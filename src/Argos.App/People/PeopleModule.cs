using Argos.App.Common;
using Argos.App.Shell;
using Argos.App.Timeline;

namespace Argos.App.People;

/// <summary>Punto de enganche del módulo `app-personas`: registra Personas y Línea temporal.</summary>
public static class PeopleModule
{
    /// <summary>Registra las vistas de las pantallas Personas y Línea temporal.</summary>
    public static void Register()
    {
        ScreenRegistry.Register(Screen.People, services => new PeopleView(services));
        ScreenRegistry.Register(Screen.Timeline, services => new TimelineView(services));
    }
}
