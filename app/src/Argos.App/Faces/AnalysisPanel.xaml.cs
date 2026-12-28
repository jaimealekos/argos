using System.Windows.Controls;
using Argos.App.Shell;
using Argos.Core.Model;

namespace Argos.App.Faces;

/// <summary>Panel lateral de análisis: ámbito, tareas elegidas y progreso con pausa y cancelación.</summary>
public partial class AnalysisPanel : UserControl
{
    private AnalysisViewModel? _viewModel;

    /// <summary>Crea el panel.</summary>
    public AnalysisPanel()
    {
        InitializeComponent();
    }

    /// <summary>Enlaza el panel con su ViewModel y rellena el selector de ámbito.</summary>
    public void Initialize(AppServices services, AnalysisViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(services);
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = viewModel;

        ScopeBox.Items.Add(new FolderChoice(null, "Toda la colección"));
        IReadOnlyList<Folder> folders = services.TryWithDatabase(session => session.Db.Catalog.GetFolders())
            ?? Array.Empty<Folder>();
        foreach (Folder folder in folders)
            ScopeBox.Items.Add(new FolderChoice(folder.RelPath, folder.RelPath));

        ScopeBox.SelectedIndex = 0;
        ScopeBox.SelectionChanged += OnScopeChanged;
    }

    private void OnScopeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is not null && ScopeBox.SelectedItem is FolderChoice choice)
            _viewModel.FolderScope = choice.RelPath;
    }

    private sealed record FolderChoice(string? RelPath, string Label)
    {
        public override string ToString() => Label;
    }
}
