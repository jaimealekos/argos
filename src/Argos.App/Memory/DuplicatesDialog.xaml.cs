using System.Windows;

namespace Argos.App.Memory;

/// <summary>Diálogo que muestra los grupos de fotos duplicadas o parecidas.</summary>
public partial class DuplicatesDialog : Window
{
    /// <summary>Crea el diálogo.</summary>
    public DuplicatesDialog() => InitializeComponent();

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
