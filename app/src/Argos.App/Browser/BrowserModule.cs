using System.Windows;
using Argos.App.Common;
using Argos.App.Shell;

namespace Argos.App.Browser;

/// <summary>Punto de enganche del módulo `app-navegador`: registra la pantalla Principal.</summary>
public static class BrowserModule
{
    /// <summary>Registra la vista de la pantalla Carpetas.</summary>
    public static void Register() =>
        ScreenRegistry.Register(Screen.Browser, services => new BrowserView(services));
}
