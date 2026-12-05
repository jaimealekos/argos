using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// La primera vez que se entra en Carpetas y se elige una subcarpeta, la rejilla central debe
/// materializar sus celdas. Antes salía vacía porque el panel virtualizante visible se había medido
/// con 0 elementos y no volvía a medirse.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class BrowserGridRealizationTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public BrowserGridRealizationTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task FirstFolderSelection_RealizesVisibleCells()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        int realized = -1;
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
            viewModel.Tree.Selected = viewModel.Tree.Root.Children.First();
            StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));

            if (browser.Workspace.FindName("PhotoItems") is ItemsControl items)
            {
                var panel = FindChild<VirtualPhotoGrid>(items);
                realized = 0;
                for (int i = 0; i < 60 && realized == 0; i++)
                {
                    browser.UpdateLayout();
                    panel?.InvalidateMeasure();
                    items.InvalidateMeasure();
                    items.InvalidateArrange();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    realized = panel is null ? -1 : VisualTreeHelper.GetChildrenCount(panel);
                }
            }

            window.Close();
        });

        services.CloseCollection();
        Assert.True(realized > 0, $"El panel visible no materializó celdas (hijos={realized}).");
    }

    private static T? FindChild<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
            return null;
        if (root is T match)
            return match;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            T? found = FindChild<T>(VisualTreeHelper.GetChild(root, index));
            if (found is not null)
                return found;
        }

        return null;
    }
}
