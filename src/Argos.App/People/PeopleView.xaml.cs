using System.Windows;
using System.Windows.Controls;
using Argos.App.Shell;

namespace Argos.App.People;

/// <summary>Pestaña Personas: rejilla de retratos y ficha de persona.</summary>
public partial class PeopleView : UserControl, IDisposable
{
    private readonly AppServices _services;
    private readonly PeopleViewModel _viewModel;
    private bool _facesHooked;

    /// <summary>Crea la pantalla sobre una colección abierta.</summary>
    public PeopleView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();

        _viewModel = new PeopleViewModel(services);
        NavigationWiring.Attach(_viewModel, services.Navigation);
        DataContext = _viewModel;

        _viewModel.OpenRequested += OnOpenRequested;
        _viewModel.CollapseRequested += (_, _) => CloseDetail();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => _viewModel.SetActive(IsVisible);
    }

    /// <summary>Vuelve a la lista de personas; la usa la pestaña «Personas» del menú superior.</summary>
    public void ShowList() => CloseDetail();

    /// <summary>Ficha abierta, si la hay; la ventana principal lee de ella la foto con el foco.</summary>
    internal PersonDetailViewModel? Detail => DetailView?.ViewModel;

    /// <summary>Ficha abierta, si la hay.</summary>
    internal PersonDetailView? DetailView => DetailRegion.Content as PersonDetailView;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_facesHooked)
        {
            _services.FacesChanged += OnFacesChanged;
            _facesHooked = true;
        }

        _viewModel.SetActive(true);
        _ = _viewModel.ReloadAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_facesHooked)
        {
            _services.FacesChanged -= OnFacesChanged;
            _facesHooked = false;
        }

        _viewModel.SetActive(false);
        Dispose();
    }

    /// <summary>
    /// Suelta la lista y la ficha abierta (con su rejilla) al cambiar de colección; antes la ficha
    /// seguía escuchando los cambios de la colección nueva.
    /// </summary>
    public void Dispose()
    {
        (DetailRegion.Content as PersonDetailView)?.Close();
        _viewModel.Dispose();
    }

    private void OnFacesChanged(object? sender, EventArgs e) => _ = _viewModel.ReloadAsync();

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PersonCard card })
            _viewModel.LoadPortrait(card);
    }

    private void OnClearQueryClick(object sender, RoutedEventArgs e) => _viewModel.Query = string.Empty;

    private void OnCardOpenClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: PersonCard card })
            _viewModel.OpenCommand.Execute(card);
    }

    private void OnCardShowPhotosClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: PersonCard card })
            _viewModel.ShowPhotosCommand.Execute(card);
    }

    private void OnOrderMostPhotos(object sender, RoutedEventArgs e) => _viewModel.Order = PeopleOrder.MostPhotos;

    private void OnOrderName(object sender, RoutedEventArgs e) => _viewModel.Order = PeopleOrder.Name;

    private void OnOrderFirstYear(object sender, RoutedEventArgs e) => _viewModel.Order = PeopleOrder.FirstYear;

    private void OnOpenRequested(object? sender, long personId) => OpenDetail(personId);

    private void OpenDetail(long personId)
    {
        CloseDetail(notifyHistory: false, reload: false);

        var detail = new PersonDetailView(_services, personId);
        detail.ReviewFacesRequested += (_, _) => CloseDetail(notifyHistory: false);
        detail.Merged += (_, targetId) => OpenDetail(targetId);
        detail.Missing += (_, _) =>
        {
            _services.Dialogs.Toast(detail.MissingMessage);
            CloseDetail();
        };

        if (_viewModel.TakePendingDetailState() is { } state)
            detail.ViewModel.Restore(state);

        DetailRegion.Content = detail;
        DetailRegion.Visibility = Visibility.Visible;
        ListRegion.Visibility = Visibility.Collapsed;
        _viewModel.SetOpenPerson(personId);
        _viewModel.AttachDetail(detail.ViewModel);
        _ = _viewModel.ReloadAsync();
    }

    private void CloseDetail(bool notifyHistory = true, bool reload = true)
    {
        if (DetailRegion.Content is PersonDetailView detail)
        {
            detail.Close();
            DetailRegion.Content = null;
        }

        DetailRegion.Visibility = Visibility.Collapsed;
        ListRegion.Visibility = Visibility.Visible;
        _viewModel.AttachDetail(null);
        _viewModel.SetOpenPerson(null, notifyHistory);
        if (reload)
            _ = _viewModel.ReloadAsync();
    }
}
