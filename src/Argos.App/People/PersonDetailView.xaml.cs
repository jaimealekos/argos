using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Argos.App.Shell;

namespace Argos.App.People;

/// <summary>
/// Ficha de persona sobre el espacio de trabajo de Carpetas (tarea-57-ficha-persona.md): la
/// columna izquierda es la ficha y la rejilla y la vista previa son las comunes.
/// </summary>
public partial class PersonDetailView : UserControl
{
    private readonly AppServices _services;
    private readonly PersonDetailViewModel _viewModel;
    private bool _servicesHooked;
    private bool _dialogOpen;

    /// <summary>Crea la ficha de una persona de una colección abierta.</summary>
    public PersonDetailView(AppServices services, long personId)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();

        _viewModel = new PersonDetailViewModel(services, personId);
        NavigationWiring.Attach(_viewModel, services.Navigation);
        DataContext = _viewModel;

        WorkspaceControl.Workspace = _viewModel.Workspace;
        WorkspaceControl.LeftPaneName = "Mostrar la ficha";
        WorkspaceControl.LeftMinWidth = PersonDetailViewModel.MinPaneWidth;
        WorkspaceControl.LeftMaxWidth = PersonDetailViewModel.MaxPaneWidth;
        WorkspaceControl.LeftDefaultWidth = PersonDetailViewModel.DefaultPaneWidth;
        WorkspaceControl.LoadLeftWidth = () => _viewModel.PaneWidth;
        WorkspaceControl.SaveLeftWidth = width => _viewModel.SavePaneWidth(width);
        WorkspaceControl.ResetLeftWidth = () => _viewModel.ResetPaneWidth();
        WorkspaceControl.AttachGridActionsMenu();

        _viewModel.Missing += (_, _) => Missing?.Invoke(this, EventArgs.Empty);
        _viewModel.Merged += (_, targetId) => Merged?.Invoke(this, targetId);
        _viewModel.ReviewFacesRequested += (_, id) => ReviewFacesRequested?.Invoke(this, id);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => _viewModel.SetActive(IsVisible);
    }

    /// <summary>Modelo de la ficha; la lista de personas delega en él el estado de navegación.</summary>
    internal PersonDetailViewModel ViewModel => _viewModel;

    /// <summary>Mensaje que se muestra al volver cuando la persona ya no existe.</summary>
    public string MissingMessage => _viewModel.MissingMessage;

    /// <summary>Suelta la rejilla y la vista previa al cerrar la ficha.</summary>
    internal void Close() => _viewModel.Dispose();

    /// <summary>La persona ha dejado de existir.</summary>
    public event EventHandler? Missing;

    /// <summary>La persona se ha fundido en otra: se abre la ficha de la que se queda.</summary>
    public event EventHandler<long>? Merged;

    /// <summary>La vista abre la mesa de caras filtrada a esta persona.</summary>
    public event EventHandler<long>? ReviewFacesRequested;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_servicesHooked)
        {
            _services.FacesChanged += OnFacesChanged;
            _servicesHooked = true;
        }

        _viewModel.SetActive(true);
        _ = _viewModel.ReloadAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_servicesHooked)
        {
            _services.FacesChanged -= OnFacesChanged;
            _servicesHooked = false;
        }

        _viewModel.SetActive(false);
    }

    private void OnFacesChanged(object? sender, EventArgs e) => _ = _viewModel.ReloadAsync();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_dialogOpen)
            return;

        if (e.PropertyName == nameof(PersonDetailViewModel.IsEditing) && _viewModel.IsEditing)
            ShowDialog(new EditPersonDialog(_viewModel));
        else if (e.PropertyName == nameof(PersonDetailViewModel.IsChoosingCover) && _viewModel.IsChoosingCover)
            ShowDialog(new PortraitDialog(_viewModel));
        else if (e.PropertyName == nameof(PersonDetailViewModel.IsMerging) && _viewModel.IsMerging)
            ShowDialog(new MergePersonDialog(_viewModel));
    }

    private void ShowDialog(Window dialog)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            dialog.Owner = owner;

        _dialogOpen = true;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
