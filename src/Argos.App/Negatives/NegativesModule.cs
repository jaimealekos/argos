using Argos.App.Common;
using Argos.App.Shell;

namespace Argos.App.Negatives;

/// <summary>Punto de enganche del módulo de negativos (tarea 116): registra la pestaña Negativos.</summary>
public static class NegativesModule
{
    /// <summary>Registra la vista de Almendros dentro de Argos.</summary>
    public static void Register() => ScreenRegistry.Register(Screen.Negatives, services => new NegativesView(services));
}
