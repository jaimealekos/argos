using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Reparto por filas del panel de la rejilla con lomos y fotos (docs/DISENO.md §14.3.2): un lomo
/// nunca se queda solo al final de una fila, las flechas ↑↓ eligen a la foto vecina más cercana y
/// el reparto se rehace al cambiar el tamaño de miniatura o la lista de elementos.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class BrowserGridPanelLayoutTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public BrowserGridPanelLayoutTests(VisualTestHost host) => _host = host;

    [Fact]
    public void Spine_IsNeverLeftAloneAtTheEndOfARow()
    {
        _host.Run(() =>
        {
            var host = Host(new GridItem[] { Photo(1), Cell(1989), Photo(2) }, cellSize: 200, width: 248);
            try
            {
                // La foto y el lomo caben, pero la foto siguiente no: el lomo baja con su foto.
                Assert.Equal(0, host.Panel.LayoutRowOf(0));
                Assert.Equal(1, host.Panel.LayoutRowOf(1));
                Assert.Equal(1, host.Panel.LayoutRowOf(2));
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    [Fact]
    public void RowNeighbor_PicksThePhotoClosestInTheAdjacentRow()
    {
        _host.Run(() =>
        {
            var host = Host(new GridItem[] { Photo(1), Photo(2), Photo(3), Photo(4) }, cellSize: 96, width: 196);
            try
            {
                Assert.Equal(2, host.Panel.RowNeighbor(0, 1));
                Assert.Equal(3, host.Panel.RowNeighbor(1, 1));
                Assert.Equal(0, host.Panel.RowNeighbor(2, -1));
                Assert.Equal(1, host.Panel.RowNeighbor(3, -1));
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    [Fact]
    public void Zoom_ReflowsTheRows()
    {
        _host.Run(() =>
        {
            var items = new List<GridItem> { Photo(1), Photo(2), Photo(3), Photo(4), Photo(5), Photo(6), Photo(7), Photo(8) };
            var host = Host(items, cellSize: 96, width: 400);
            try
            {
                int atSmall = host.Panel.LayoutRowCount;
                host.Panel.CellSize = 320;
                host.Panel.InvalidateMeasure();
                host.Control.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                Assert.True(host.Panel.LayoutRowCount > atSmall,
                    $"El reparto no cambió con el zoom (filas={host.Panel.LayoutRowCount}).");
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    [Fact]
    public void ReplacingItems_WithTheSameCount_ReflowsTheRows()
    {
        _host.Run(() =>
        {
            var host = Host(new GridItem[] { Photo(1), Photo(2), Photo(3), Photo(4) }, cellSize: 96, width: 196);
            try
            {
                Assert.Equal(0, host.Panel.LayoutRowOf(1));

                // Mismo número de elementos y mismo tamaño: sin invalidar la caché quedarían filas viejas.
                host.Control.ItemsSource = new List<GridItem> { Photo(1), Cell(1989), Photo(2), Photo(3) };
                host.Control.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                Assert.Equal(host.Panel.LayoutRowOf(1), host.Panel.LayoutRowOf(2));
                Assert.True(host.Panel.LayoutRowOf(1) > 0, "El lomo debió bajar de la primera fila.");
            }
            finally
            {
                host.Window.Close();
            }
        });
    }

    private static PhotoCell Photo(long id) => new(id, $"foto-{id}.jpg", "1989.08.11 Playa");

    private static YearSpineCell Cell(int year) => YearSpineCell.Create(year, 3, 200);

    /// <summary>Anfitrión mínimo con un `ItemsControl` y el panel virtualizante, ya medido.</summary>
    private HostedGrid Host(IList<GridItem> items, double cellSize, double width)
    {
        var factory = new FrameworkElementFactory(typeof(VirtualPhotoGrid));
        factory.SetValue(VirtualPhotoGrid.CellSizeProperty, cellSize);
        var control = new ItemsControl
        {
            ItemsSource = items,
            ItemsPanel = new ItemsPanelTemplate { VisualTree = factory },
            Width = width,
            Height = 600,
        };

        var window = new Window
        {
            Content = control,
            Width = width,
            Height = 600,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        control.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        VirtualPhotoGrid panel = FindChild<VirtualPhotoGrid>(control)
            ?? throw new InvalidOperationException("El panel no se materializó.");
        return new HostedGrid(window, control, panel);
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

    /// <summary>Ventana, control y panel de una prueba, para cerrar la ventana al terminar.</summary>
    private sealed record HostedGrid(Window Window, ItemsControl Control, VirtualPhotoGrid Panel);
}
