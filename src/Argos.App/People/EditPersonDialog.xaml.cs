using System.Windows;

namespace Argos.App.People;

/// <summary>Ventana modal «Editar persona» (tarea-57-ficha-persona.md §4.2).</summary>
public partial class EditPersonDialog : Window
{
    private readonly PersonDetailViewModel _viewModel;

    /// <summary>Crea la ventana con la ficha como contexto.</summary>
    public EditPersonDialog(PersonDetailViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => NameBox.Focus();
        Closed += (_, _) =>
        {
            if (viewModel.IsEditing)
                viewModel.CancelEdit();
        };
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        try
        {
            if (!await _viewModel.SaveDetailsAsync())
            {
                if (!_viewModel.IsEditing)
                    Close();
                return;
            }

            Close();
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
