using System.Windows.Controls;
using Argos.App.Browser;
using Argos.App.Shell;

namespace Argos.App.Timeline;

/// <summary>
/// Pestaña Línea temporal: la vista de Carpetas con la columna de años en vertical
/// (docs/diseno-grafico/tarea-38-linea-temporal.md).
/// </summary>
public partial class TimelineView : UserControl, IScreenActivation, IDisposable
{
    private readonly AppServices _services;
    private readonly TimelineViewModel _viewModel;
    private long _loadedVersion = -1;

    /// <summary>Crea la pantalla sobre una colección abierta.</summary>
    public TimelineView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();
        _viewModel = new TimelineViewModel(services);
        NavigationWiring.Attach(_viewModel, services.Navigation);
        DataContext = _viewModel;

        WorkspaceControl.Workspace = _viewModel.Workspace;
        WorkspaceControl.LeftPaneName = "Mostrar los años";
        WorkspaceControl.LeftMinWidth = TimelineViewModel.MinYearsWidth;
        WorkspaceControl.LeftMaxWidth = TimelineViewModel.MaxYearsWidth;
        WorkspaceControl.LeftDefaultWidth = TimelineViewModel.DefaultYearsWidth;
        WorkspaceControl.LoadLeftWidth = () => _viewModel.YearsWidth;
        WorkspaceControl.SaveLeftWidth = width => _viewModel.SaveYearsWidth(width);
        WorkspaceControl.ResetLeftWidth = () => _viewModel.ResetYearsWidth();
        WorkspaceControl.AttachGridActionsMenu();

        Loaded += (_, _) =>
        {
            _viewModel.SetActive(true);
            Reload();
        };
        Unloaded += (_, _) => Dispose();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                _viewModel.SetActive(false);
        };
    }

    /// <summary>Suelta la rejilla al cambiar de colección, sin esperar a <c>Unloaded</c> (tarea 157).</summary>
    public void Dispose() => _viewModel.Dispose();

    /// <summary>Al volver a la pestaña, recarga solo si hay avisos pendientes o cambió el catálogo.</summary>
    public void OnActivated()
    {
        if (_viewModel.SetActive(true))
            _loadedVersion = _services.CatalogVersion;
        else if (_services.CatalogVersion != _loadedVersion)
            Reload();
    }

    private void Reload()
    {
        _loadedVersion = _services.CatalogVersion;
        _ = _viewModel.ReloadAsync();
    }
}
