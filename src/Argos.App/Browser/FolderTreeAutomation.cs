using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;

namespace Argos.App.Browser;

/// <summary>
/// Árbol de carpetas con selección múltiple: expone al lector de pantalla que se pueden elegir
/// varias filas a la vez (docs/DISENO.md §14.2.4).
/// </summary>
public sealed class FolderTreeView : TreeView
{
    /// <summary>Modelo del árbol, tomado del contexto de datos de la pantalla o del propio árbol.</summary>
    internal FolderTreeViewModel? Model =>
        DataContext as FolderTreeViewModel ?? (DataContext as BrowserViewModel)?.Tree;

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new FolderTreeAutomationPeer(this);

    /// <inheritdoc />
    protected override DependencyObject GetContainerForItemOverride() => new FolderTreeItem();

    /// <inheritdoc />
    protected override bool IsItemItsOwnContainerOverride(object item) => item is FolderTreeItem;
}

/// <summary>Fila del árbol: expone su estado de selección con `SelectionItemPattern` (§14.2.4).</summary>
public sealed class FolderTreeItem : TreeViewItem
{
    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer() => new FolderTreeItemAutomationPeer(this);

    /// <inheritdoc />
    protected override DependencyObject GetContainerForItemOverride() => new FolderTreeItem();

    /// <inheritdoc />
    protected override bool IsItemItsOwnContainerOverride(object item) => item is FolderTreeItem;

    /// <summary>Fila del árbol a la que pertenece este contenedor.</summary>
    internal FolderNode? Node => DataContext as FolderNode;

    /// <summary>Árbol que contiene esta fila, o null.</summary>
    internal FolderTreeView? Tree
    {
        get
        {
            DependencyObject? current = this;
            while (current is not null && current is not FolderTreeView)
                current = VisualTreeHelper.GetParent(current);
            return current as FolderTreeView;
        }
    }
}

/// <summary>Peer del árbol: dice que admite varias seleccionadas y cuáles son.</summary>
internal sealed class FolderTreeAutomationPeer : TreeViewAutomationPeer, ISelectionProvider
{
    public FolderTreeAutomationPeer(TreeView owner) : base(owner)
    {
    }

    bool ISelectionProvider.CanSelectMultiple => true;

    bool ISelectionProvider.IsSelectionRequired => false;

    /// <inheritdoc />
    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Selection ? this : base.GetPattern(patternInterface);

    IRawElementProviderSimple[] ISelectionProvider.GetSelection()
    {
        var selected = new List<IRawElementProviderSimple>();
        foreach (FolderTreeItem item in SelectedItemsIn(Owner))
        {
            if (UIElementAutomationPeer.CreatePeerForElement(item) is { } peer)
                selected.Add(ProviderFromPeer(peer));
        }

        return selected.ToArray();
    }

    private static IEnumerable<FolderTreeItem> SelectedItemsIn(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is FolderTreeItem { Node.IsSelected: true } item)
                yield return item;
            foreach (FolderTreeItem nested in SelectedItemsIn(child))
                yield return nested;
        }
    }
}

/// <summary>Peer de una fila: `SelectionItemPattern` sobre el estado del ViewModel (§14.2.4).</summary>
internal sealed class FolderTreeItemAutomationPeer : TreeViewItemAutomationPeer, ISelectionItemProvider
{
    public FolderTreeItemAutomationPeer(TreeViewItem owner) : base(owner)
    {
    }

    bool ISelectionItemProvider.IsSelected => Row?.Node?.IsSelected == true;

    IRawElementProviderSimple ISelectionItemProvider.SelectionContainer
    {
        get
        {
            if (Row?.Tree is { } tree && UIElementAutomationPeer.CreatePeerForElement(tree) is { } peer)
                return ProviderFromPeer(peer);
            return null!;
        }
    }

    /// <inheritdoc />
    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.SelectionItem ? this : base.GetPattern(patternInterface);

    void ISelectionItemProvider.AddToSelection()
    {
        if (Row is { Node: { IsSelected: false } node, Tree.Model: { } model })
            model.ToggleSelection(node);
    }

    void ISelectionItemProvider.RemoveFromSelection()
    {
        if (Row is { Node: { IsSelected: true } node, Tree.Model: { } model })
            model.ToggleSelection(node);
    }

    void ISelectionItemProvider.Select()
    {
        if (Row is { Node: { } node, Tree.Model: { } model })
            model.SelectSingle(node);
    }

    private FolderTreeItem? Row => Owner as FolderTreeItem;
}
