using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Accesibilidad del árbol de carpetas (docs/DISENO.md §14.2.4): el lector de pantalla debe saber
/// que se pueden elegir varias filas y qué filas están seleccionadas.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FolderTreeAutomationTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FolderTreeAutomationTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task Tree_CanSelectMultiple_AndAnnouncesTheSelectedRows()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var window = new Window
            {
                Content = browser,
                Width = 900,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var viewModel = (BrowserViewModel)browser.DataContext;
            var tree = (FolderTreeView)browser.LeftPane.FindName("FolderTree")!;
            tree.UpdateLayout();

            var treePeer = UIElementAutomationPeer.CreatePeerForElement(tree)!;
            var selection = (ISelectionProvider)treePeer.GetPattern(PatternInterface.Selection)!;
            Assert.True(selection.CanSelectMultiple);

            FolderNode first = viewModel.Tree.Root.Children[0];
            FolderNode second = viewModel.Tree.Root.Children[1];
            viewModel.Tree.SelectSingle(first);
            viewModel.Tree.ToggleSelection(second);

            Assert.Equal(2, selection.GetSelection().Length);

            FolderTreeItem? row = FindRow(tree, first);
            Assert.NotNull(row);
            var rowPeer = UIElementAutomationPeer.CreatePeerForElement(row!);
            var item = (ISelectionItemProvider)rowPeer.GetPattern(PatternInterface.SelectionItem)!;
            Assert.True(item.IsSelected);

            window.Close();
        });

        services.CloseCollection();
    }

    private static FolderTreeItem? FindRow(DependencyObject parent, FolderNode node)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is FolderTreeItem item && ReferenceEquals(item.Node, node))
                return item;
            FolderTreeItem? found = FindRow(child, node);
            if (found is not null)
                return found;
        }

        return null;
    }
}
