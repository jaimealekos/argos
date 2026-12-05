using System.Windows;
using System.Windows.Input;

namespace Argos.App.People;

/// <summary>Ventana modal «Fundir personas» (tarea-57-ficha-persona.md §4.3).</summary>
public partial class MergePersonDialog : Window
{
    private readonly PersonDetailViewModel _viewModel;

    /// <summary>Crea la ventana con la ficha como contexto.</summary>
    public MergePersonDialog(PersonDetailViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => SearchBox.Focus();
        Closed += (_, _) =>
        {
            if (viewModel.IsMerging)
                viewModel.CloseMerge();
        };
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (_viewModel.MergeTarget is not { } target)
            return;

        MergeButton.IsEnabled = false;
        try
        {
            await _viewModel.MergeWithAsync(target);
            if (!_viewModel.IsMerging)
                Close();
        }
        finally
        {
            MergeButton.IsEnabled = true;
        }
    }

    private void OnTargetDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.MergeTarget is not null)
            OnMerge(sender, e);
    }
}
