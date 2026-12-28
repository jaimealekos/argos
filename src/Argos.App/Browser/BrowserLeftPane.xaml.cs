using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Argos.App.Browser;

/// <summary>
/// Columna izquierda de la pestaña Carpetas: el
/// árbol de carpetas y su ratón/teclado. La hospeda el <see cref="PhotoWorkspace"/>.
/// </summary>
public partial class BrowserLeftPane : UserControl
{
    /// <summary>Crea la columna izquierda del navegador.</summary>
    public BrowserLeftPane() => InitializeComponent();

    private BrowserViewModel ViewModel => (BrowserViewModel)DataContext;

    /// <summary>Desplaza el árbol hasta la fila de la carpeta seleccionada, si está creada.</summary>
    internal void ScrollToSelected()
    {
        if (ViewModel.Tree.Selected is not { } selected)
            return;

        ItemsControl? parent = FolderTree;
        foreach (FolderNode ancestor in ViewModel.Tree.AncestorsOfSelected())
            parent = parent?.ItemContainerGenerator.ContainerFromItem(ancestor) as ItemsControl;

        if (parent?.ItemContainerGenerator.ContainerFromItem(selected) is TreeViewItem row)
        {
            // Solo la fila: el contenedor incluye también las subcarpetas desplegadas.
            double rowHeight = (double)FindResource("Argos.Height.TreeRow");
            row.BringIntoView(new Rect(0, 0, row.ActualWidth, rowHeight));
        }
    }

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FolderNode node)
        {
            ViewModel.Tree.Selected = node;
            CloseOverlay();
        }
    }

    /// <summary>
    /// Ratón del árbol: clic, Ctrl+clic, Mayús+clic y Ctrl+Mayús+clic.
    /// El chevron despliega o pliega sin cambiar la selección.
    /// </summary>
    private void OnTreeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        FolderNode? node = FindFolderNode(source);
        if (node is null)
            return;

        if (IsWithinExpander(source))
        {
            node.IsExpanded = !node.IsExpanded;
            e.Handled = true;
            return;
        }

        FolderTree.Focus();
        if (e.ClickCount == 2)
        {
            // En una colección de negativos el doble clic lleva al carrete de la carpeta;
            // una carpeta sin carrete sigue plegando y desplegando.
            if (!ViewModel.OpenRollOfFolder(node.RelPath))
                node.IsExpanded = !node.IsExpanded;
            e.Handled = true;
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (ctrl && shift)
            ViewModel.Tree.AddRange(node);
        else if (shift)
            ViewModel.Tree.ExtendSelection(node);
        else if (ctrl)
            ViewModel.Tree.ToggleSelection(node);
        else
            ViewModel.Tree.SelectSingle(node);

        e.Handled = true;
        CloseOverlay();
    }

    /// <summary>Mayús+↑↓ amplía el intervalo; Ctrl+↑↓ mueve el foco; Ctrl+Espacio alterna.</summary>
    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        switch (e.Key)
        {
            case Key.Down:
                if (ctrl)
                    ViewModel.Tree.MoveFocusOnly(1);
                else
                    ViewModel.Tree.MoveFocus(1, shift);
                e.Handled = true;
                break;
            case Key.Up:
                if (ctrl)
                    ViewModel.Tree.MoveFocusOnly(-1);
                else
                    ViewModel.Tree.MoveFocus(-1, shift);
                e.Handled = true;
                break;
            case Key.Space when ctrl:
                ViewModel.Tree.ToggleFocused();
                e.Handled = true;
                break;
        }
    }

    private void OnCollapseAllClick(object sender, RoutedEventArgs e) => ViewModel.Tree.CollapseAllCommand.Execute(null);

    private void OnFolderAnalyzeClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is FolderNode node)
            ViewModel.Tree.AnalyzeCommand.Execute(node);
    }

    private void OnFolderNoteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is FolderNode node)
            ViewModel.Tree.EditNoteCommand.Execute(node);
    }

    private void OnFolderPlaceClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is FolderNode node)
            ViewModel.Tree.SetPlaceCommand.Execute(node);
    }

    private void OnFolderExplorerClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is FolderNode node)
            ViewModel.Tree.ShowInExplorerCommand.Execute(node);
    }

    /// <summary>Cierra la columna superpuesta si esta columna va dentro de una (ventana estrecha).</summary>
    private void CloseOverlay()
    {
        DependencyObject? ancestor = VisualTreeHelper.GetParent(this);
        while (ancestor is not null and not PhotoWorkspace)
            ancestor = VisualTreeHelper.GetParent(ancestor);
        (ancestor as PhotoWorkspace)?.CloseLeftOverlay();
    }

    /// <summary>Fila del árbol a la que pertenece el elemento indicado, o null.</summary>
    private static FolderNode? FindFolderNode(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: FolderNode node })
                return node;
            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    /// <summary>El clic cayó en el chevron de despliegue (no debe cambiar la selección).</summary>
    private static bool IsWithinExpander(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ToggleButton)
                return true;
            if (source is TreeViewItem)
                return false;
            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }
}
