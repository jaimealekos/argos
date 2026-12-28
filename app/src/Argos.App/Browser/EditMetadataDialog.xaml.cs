using System.Windows;

namespace Argos.App.Browser;

/// <summary>Ventana modal «Editar metadatos»: cambia la fecha de una selección de fotos.</summary>
public partial class EditMetadataDialog : Window
{
    private readonly EditMetadataViewModel _viewModel;

    /// <summary>Crea la ventana con el formulario ya cargado.</summary>
    public EditMetadataDialog(EditMetadataViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Saved += OnSaved;
        Closed += (_, _) => viewModel.Saved -= OnSaved;
    }

    private void OnSaved(object? sender, EventArgs e) => DialogResult = true;
}
