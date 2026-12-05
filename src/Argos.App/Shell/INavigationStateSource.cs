namespace Argos.App.Shell;

/// <summary>
/// Una pantalla que sabe capturar su estado de navegación y restaurarlo. El <see cref="ShellViewModel"/>
/// la registra para apilar cada navegación relevante y para restaurar el paso al ir Atrás o Adelante.
/// </summary>
public interface INavigationStateSource
{
    /// <summary>Se dispara cuando la pantalla navega de forma que merece un paso nuevo.</summary>
    event EventHandler? NavigationChanged;

    /// <summary>Estado actual de la pantalla, listo para apilar.</summary>
    NavigationState Capture();

    /// <summary>Restaura el estado indicado. No debe apilar un paso nuevo.</summary>
    void Restore(NavigationState state);
}
