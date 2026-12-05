using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Browser;

namespace Argos.App.Timeline;

/// <summary>
/// Columna izquierda de la Línea temporal (docs/diseno-grafico/tarea-38-linea-temporal.md §3–§7):
/// la gráfica de años en vertical. La hospeda el espacio de trabajo común.
/// </summary>
public partial class TimelineLeftPane : UserControl
{
    /// <summary>Crea la columna de años.</summary>
    public TimelineLeftPane() => InitializeComponent();

    private TimelineViewModel ViewModel => (TimelineViewModel)DataContext;

    /// <summary>Clic en una fila: elige el año o la década y cierra la superposición si la hay.</summary>
    private void OnRowsMouseDown(object sender, MouseButtonEventArgs e)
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

    private void OnUndatedMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        _ = ViewModel.SelectUndatedCommand.ExecuteAsync(null);
        SyncSelectedItem();
        CloseOverlay();
        e.Handled = true;
    }

    /// <summary>La cabecera «Años … N con fecha» quita el filtro de año o década.</summary>
    private void OnAllYearsMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        _ = ViewModel.SelectAllYearsAsync();
        SyncSelectedItem();
        CloseOverlay();
        e.Handled = true;
    }

    /// <summary>Teclado de la lista (docs/diseno-grafico/tarea-38-linea-temporal.md §7).</summary>
    private void OnRowsKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _ = ViewModel.MoveToNextYearAsync();
                break;
            case Key.Up:
                _ = ViewModel.MoveToPreviousYearAsync();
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

    /// <summary>La lista sigue al año o la década elegidos con las flechas.</summary>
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

        // «Todos los años» u otro periodo no representado en la lista: sin fila marcada.
        YearsList.SelectedItem = null;
    }

    /// <summary>Trae a la vista la fila elegida, sin animación.</summary>
    private void ScrollToSelection()
    {
        if (YearsList.SelectedItem is TimelineRow row)
            YearsList.ScrollIntoView(row);
    }

    /// <summary>Pasa el foco a la rejilla del espacio de trabajo común.</summary>
    private void FocusGrid() => AncestorWorkspace()?.FocusGrid();

    /// <summary>Cierra la columna superpuesta si esta columna va dentro de una (ventana estrecha).</summary>
    private void CloseOverlay() => AncestorWorkspace()?.CloseLeftOverlay();

    /// <summary>El <c>PhotoWorkspace</c> que hospeda esta columna, o null.</summary>
    private PhotoWorkspace? AncestorWorkspace()
    {
        DependencyObject? ancestor = VisualTreeHelper.GetParent(this);
        while (ancestor is not null and not PhotoWorkspace)
            ancestor = VisualTreeHelper.GetParent(ancestor);
        return ancestor as PhotoWorkspace;
    }

    /// <summary>Fila a la que pertenece el elemento indicado, o null.</summary>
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
