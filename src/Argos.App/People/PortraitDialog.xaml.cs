using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Argos.App.People;

/// <summary>Ventana modal «Cambiar retrato» (tarea-57-ficha-persona.md §4.1).</summary>
public partial class PortraitDialog : Window
{
    private readonly PersonDetailViewModel _viewModel;

    /// <summary>Crea la ventana con la ficha como contexto.</summary>
    public PortraitDialog(PersonDetailViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (viewModel.IsChoosingCover)
                viewModel.CloseCoverChooser();
        };
        Loaded += (_, _) => FocusCurrentFace();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PersonDetailViewModel.IsChoosingCover) && !_viewModel.IsChoosingCover)
            Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnShowMoreFacesClick(object sender, RoutedEventArgs e)
    {
        int firstNew = _viewModel.FaceChoices.Count;
        _viewModel.ShowMoreFacesCommand.Execute(null);
        if (_viewModel.FaceChoices.Count <= firstNew)
            return;

        FaceChoice first = _viewModel.FaceChoices[firstNew];
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FocusFace(first)));
    }

    private void FocusCurrentFace()
    {
        FaceChoice? current = _viewModel.FaceChoices.FirstOrDefault(choice => choice.IsCurrent);
        if (current is not null)
            FocusFace(current);
    }

    private void FocusFace(FaceChoice choice)
    {
        if (FaceChoiceList.ItemContainerGenerator.ContainerFromItem(choice) is DependencyObject container
            && FindButton(container) is { } button)
        {
            button.Focus();
        }
    }

    private static Button? FindButton(DependencyObject root)
    {
        if (root is Button button)
            return button;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindButton(VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;
        }

        return null;
    }
}
