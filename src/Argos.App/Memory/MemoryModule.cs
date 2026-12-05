using System.Windows;
using Argos.App.Shell;

namespace Argos.App.Memory;

/// <summary>
/// Punto de enganche del módulo de memoria: los diálogos de exportar y duplicados. Se
/// registra en el arranque y abre sus ventanas cuando lo pide el resto de la aplicación.
/// </summary>
public static class MemoryModule
{
    /// <summary>
    /// Punto de enganche del módulo. No registra ninguna pantalla (sus diálogos los abre el
    /// resto de la aplicación con los métodos Open*); se mantiene para el arranque.
    /// </summary>
    public static void Register()
    {
    }

    /// <summary>Abre el diálogo de exportación para una selección de fotos.</summary>
    public static void OpenExport(AppServices services, IReadOnlyList<long> photoIds, string title)
    {
        var viewModel = new ExportViewModel(services, photoIds, title);
        var window = new ExportDialog(viewModel, services.Dialogs) { DataContext = viewModel };
        Show(window);
    }

    /// <summary>Abre el diálogo de duplicados de la colección abierta.</summary>
    public static void OpenDuplicates(AppServices services)
    {
        var viewModel = new DuplicatesViewModel(services);
        NavigationWiring.Attach(viewModel, services.Navigation);
        var window = new DuplicatesDialog { DataContext = viewModel };
        viewModel.ShowInFolderRequested += (_, _) => window.Close();
        Show(window);
    }

    private static void Show(Window window)
    {
        if (Application.Current?.MainWindow is { IsLoaded: true } owner)
            window.Owner = owner;
        window.Show();
    }
}
