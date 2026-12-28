using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Argos.App.Shell;

namespace Argos.App.Browser;

/// <summary>
/// Pantalla Principal (pestaña Carpetas): árbol de carpetas sobre el espacio de trabajo común.
/// </summary>
public partial class BrowserView : UserControl, IScreenActivation, IDisposable
{
    private readonly BrowserViewModel _viewModel;
    private readonly AppServices _services;
    private long _loadedVersion = -1;

    /// <summary>Crea la vista sobre una colección abierta.</summary>
    public BrowserView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();
        _viewModel = new BrowserViewModel(services);
        NavigationWiring.Attach(_viewModel, services.Navigation);
        DataContext = _viewModel;

        WorkspaceControl.Workspace = _viewModel.Workspace;
        WorkspaceControl.LeftPaneName = "Mostrar las carpetas";
        WorkspaceControl.LeftMinWidth = _viewModel.TreeMinWidth;
        WorkspaceControl.LeftMaxWidth = _viewModel.TreeMaxWidth;
        WorkspaceControl.LeftDefaultWidth = _viewModel.TreeDefaultWidth;
        WorkspaceControl.LoadLeftWidth = () => _viewModel.TreeWidth;
        WorkspaceControl.SaveLeftWidth = width => _viewModel.SaveTreeWidth(width);
        WorkspaceControl.AttachGridActionsMenu();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Filtro del navegador; lo usa la caja de búsqueda de la barra superior.</summary>
    internal FilterBarViewModel Filter => _viewModel.Filter;

    /// <summary>Espacio de trabajo común (rejilla y vista previa); lo usan las pruebas visuales.</summary>
    internal PhotoWorkspace Workspace => WorkspaceControl;

    /// <summary>Columna izquierda del navegador; la usan las pruebas visuales.</summary>
    internal BrowserLeftPane LeftPane => (BrowserLeftPane)WorkspaceControl.LeftPane!;

    /// <summary>Suelta la rejilla al cambiar de colección, sin esperar a <c>Unloaded</c>.</summary>
    public void Dispose() => _viewModel.Dispose();

    private void OnUnloaded(object sender, RoutedEventArgs e) => Dispose();

    private async void OnLoaded(object sender, RoutedEventArgs e) => await ApplyPendingAsync();

    /// <summary>Al volver a la pestaña: aplica la navegación pendiente o recarga si el catálogo cambió.</summary>
    public void OnActivated()
    {
        if (_services.Navigation.HasPendingBrowser || _services.CatalogVersion != _loadedVersion)
            _ = ApplyPendingAsync();
    }

    private async Task ApplyPendingAsync()
    {
        BrowserNavigation? request = _services.Navigation.TakePendingBrowser();
        if (request is not null)
        {
            _viewModel.ApplyNavigationFilter(request.Filter);
            // Las filas recién desplegadas no existen hasta la siguiente pasada de maquetación.
            _ = Dispatcher.InvokeAsync(LeftPane.ScrollToSelected, DispatcherPriority.Loaded);
        }

        await _viewModel.ApplyCurrentAsync();

        if (request?.SelectPhotoId is long photoId)
        {
            WorkspaceControl.SelectPhoto(photoId);
            if (request.OpenPreview)
                _viewModel.PreviewOpen = true;
        }

        _loadedVersion = _services.CatalogVersion;
    }
}
