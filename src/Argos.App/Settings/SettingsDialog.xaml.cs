using System.Windows;

namespace Argos.App.Settings;

/// <summary>Diálogo de ajustes de Argos.</summary>
public partial class SettingsDialog : Window
{
    private readonly SettingsViewModel _viewModel;

    /// <summary>Crea el diálogo sobre su ViewModel.</summary>
    public SettingsDialog(SettingsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Closed += (_, _) => _viewModel.Dispose();
        if (viewModel.StartInTranscription)
            Loaded += (_, _) => TranscriptionSection.BringIntoView();
    }
}
