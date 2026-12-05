using System.Windows;
using Argos.App.Shell;
using Argos.Core.Export;

namespace Argos.App.Memory;

/// <summary>Diálogo de exportación: formato, destino y opciones.</summary>
public partial class ExportDialog : Window
{
    private readonly ExportViewModel _viewModel;
    private readonly IDialogService _dialogs;

    /// <summary>Crea el diálogo con su ViewModel y el servicio de diálogos.</summary>
    public ExportDialog(ExportViewModel viewModel, IDialogService dialogs)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));

        InitializeComponent();
        KindBox.ItemsSource = viewModel.Kinds;
        NamesBox.ItemsSource = Enum.GetValues<NamePattern>();
    }

    private void OnChooseTarget(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Kind == ExportKind.Jpeg || _viewModel.Kind == ExportKind.Xmp)
        {
            string? folder = _dialogs.PickFolder("Elige la carpeta de destino");
            if (folder is not null)
                _viewModel.Target = folder;
            return;
        }

        string? file = _dialogs.PickSaveFile("Elige el fichero PDF", "Documentos PDF (*.pdf)|*.pdf", "Argos.pdf");
        if (file is not null)
            _viewModel.Target = file;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
