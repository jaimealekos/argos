using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Timeline;

namespace Argos.App.People;

/// <summary>
/// Columna izquierda de la ficha de persona (docs/diseno-grafico/tarea-57-ficha-persona.md §3):
/// identidad, acciones, nota, «aparece con» y años. La hospeda el espacio de trabajo común.
/// </summary>
public partial class PersonLeftPane : UserControl
{
    /// <summary>Crea la columna de la ficha.</summary>
    public PersonLeftPane() => InitializeComponent();

    private PersonDetailViewModel ViewModel => (PersonDetailViewModel)DataContext;

    /// <summary>Clic en una fila de año, década, «Todos los años» o «Sin fecha».</summary>
    private void OnYearsMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        TimelineRow? row = FindRow(e.OriginalSource as DependencyObject);
        if (row is null || !row.IsInteractive)
            return;

        YearsList.SelectedItem = row;
        YearsList.Focus();
        _ = ViewModel.SelectRowCommand.ExecuteAsync(row);
        SyncSelectedItem();
        ScrollToSelection();
        CloseOverlay();
        e.Handled = true;
    }

    /// <summary>Teclado de la lista de años (tarea-57-ficha-persona.md §3.3).</summary>
    private void OnYearsKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _ = ViewModel.MoveToNextAsync();
                break;
            case Key.Up:
                _ = ViewModel.MoveToPreviousAsync();
                break;
            case Key.Left:
                _ = ViewModel.MoveToDecadeAsync();
                break;
            case Key.Right:
                _ = ViewModel.MoveIntoDecadeAsync();
                break;
            case Key.Home:
                _ = ViewModel.MoveToFirstAsync();
                break;
            case Key.End:
                _ = ViewModel.MoveToLastAsync();
                break;
            case Key.PageUp:
                _ = ViewModel.MoveToPreviousDecadeAsync();
                break;
            case Key.PageDown:
                _ = ViewModel.MoveToNextDecadeAsync();
                break;
            case Key.Escape:
                _ = ViewModel.ClearSelectionCommand.ExecuteAsync(null);
                break;
            case Key.Enter:
            case Key.Tab:
                FocusGrid();
                e.Handled = true;
                CloseOverlay();
                return;
            default:
                return;
        }

        SyncSelectedItem();
        ScrollToSelection();
        e.Handled = true;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
            ButtonMenu.Open(menu, button);
    }

    private void SyncSelectedItem()
    {
        foreach (object item in YearsList.Items)
        {
            if (item is TimelineRow { IsSelected: true } row)
            {
                YearsList.SelectedItem = row;
                return;
            }
        }

        YearsList.SelectedItem = null;
    }

    private void ScrollToSelection()
    {
        if (YearsList.SelectedItem is TimelineRow row)
            YearsList.ScrollIntoView(row);
    }

    private void FocusGrid() => AncestorWorkspace()?.FocusGrid();

    private void CloseOverlay() => AncestorWorkspace()?.CloseLeftOverlay();

    private PhotoWorkspace? AncestorWorkspace()
    {
        DependencyObject? ancestor = VisualTreeHelper.GetParent(this);
        while (ancestor is not null and not PhotoWorkspace)
            ancestor = VisualTreeHelper.GetParent(ancestor);
        return ancestor as PhotoWorkspace;
    }

    private static TimelineRow? FindRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: TimelineRow row })
                return row;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : null;
        }

        return null;
    }
}
