using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Enrutado del clic en la rejilla. No se puede instanciar <see cref="BrowserView"/> sin
/// <see cref="Application"/> (su XAML resuelve StaticResource de App.xaml), así que se monta un
/// ItemsControl con el mismo enganche (PreviewMouseDown/PreviewMouseUp) y se comprueba que un clic
/// sobre una celda llega al manejador y la selecciona.
/// </summary>
public class PhotoGridClickRoutingTests
{
    [Fact]
    public async Task PreviewMouseOnCell_ReachesGridHandler_AndSelectsCell()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());

        PhotoCell? selected = null;
        StaPump.Run(dispatcher =>
        {
            var template = new DataTemplate();
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.WidthProperty, 120d);
            border.SetValue(FrameworkElement.HeightProperty, 120d);
            border.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            template.VisualTree = border;

            var items = new ItemsControl
            {
                ItemsSource = grid.Cells,
                ItemTemplate = template,
                Focusable = true,
            };
            items.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left)
                    return;
                PhotoCell? cell = FindCell(e.OriginalSource as DependencyObject);
                if (cell is not null)
                {
                    selected = cell;
                    grid.SelectSingle(cell);
                }
            };

            var window = new Window
            {
                Content = items,
                Width = 400,
                Height = 300,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var container = (FrameworkElement)items.ItemContainerGenerator.ContainerFromIndex(2)!;
            container.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseDownEvent,
            });
            container.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseUpEvent,
            });

            window.Close();
        }, TimeSpan.FromSeconds(30));

        Assert.NotNull(selected);
        Assert.Same(selected, grid.Current);
        Assert.Contains(selected, grid.Selection);
        services.CloseCollection();
    }

    [Fact]
    public async Task OpenViewer_WithMultipleSelection_StartIndexPointsAtCurrent()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        await browser.Grid.ApplyAsync(new PhotoFilter());

        var nav = new NavigationService();
        ViewerNavigation? captured = null;
        nav.ViewerRequested += (_, request) => captured = request;
        NavigationWiring.Attach(browser, nav);

        PhotoCell current = browser.Grid.Cells[4];
        browser.Grid.SelectSingle(browser.Grid.Cells[2]);
        browser.Grid.ToggleSelection(current);
        Assert.Same(current, browser.Grid.Current);

        browser.Grid.OpenViewerCommand.Execute(null);

        Assert.NotNull(captured);
        Assert.Equal(2, captured!.PhotoIds.Count);
        Assert.Equal(1, captured.StartIndex);
        Assert.Equal(current.PhotoId, captured.PhotoIds[captured.StartIndex]);
        services.CloseCollection();
    }

    private static PhotoCell? FindCell(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is FrameworkElement { DataContext: PhotoCell cell })
                return cell;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : null;
        }

        return null;
    }
}
