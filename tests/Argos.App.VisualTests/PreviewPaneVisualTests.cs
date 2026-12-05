using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// El lienzo de la vista previa debe medir y colocar sus celdas con 1, 2 y 4 fotos, sin
/// solaparse (docs/DISENO.md §8.2.5).
/// </summary>
[Collection(VisualTestCollection.Name)]
public class PreviewPaneVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public PreviewPaneVisualTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void PreviewPane_WithSyntheticPhotos_LaysOutCellsWithoutOverlap(int count)
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());

        double minWidth = double.MaxValue;
        double minHeight = double.MaxValue;
        bool overlap = false;
        int cells = -1;

        _host.Run(() =>
        {
            var viewModel = new PreviewPanelViewModel(services) { SettleDelayOverride = TimeSpan.Zero };
            viewModel.ThumbnailHook = _ => Synthetic(64, 48);

            var pane = new PreviewPane { DataContext = viewModel };
            var window = new Window
            {
                Content = pane,
                Width = 700,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            viewModel.Show(Enumerable.Range(1, count)
                .Select(id => new PreviewItem(id, $"f{id}.jpg")).ToArray());

            var mosaic = pane.MosaicControl;
            mosaic.UpdateLayout();
            viewModel.SetCanvasSize(Math.Max(0, mosaic.ActualWidth), Math.Max(0, mosaic.ActualHeight));
            pane.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            cells = viewModel.Tiles.Count;
            foreach (PreviewTile tile in viewModel.Tiles)
            {
                minWidth = Math.Min(minWidth, tile.Width);
                minHeight = Math.Min(minHeight, tile.Height);
            }

            for (int a = 0; a < viewModel.Tiles.Count; a++)
            {
                for (int b = a + 1; b < viewModel.Tiles.Count; b++)
                {
                    PreviewTile first = viewModel.Tiles[a];
                    PreviewTile second = viewModel.Tiles[b];
                    if (first.X < second.X + second.Width && second.X < first.X + first.Width &&
                        first.Y < second.Y + second.Height && second.Y < first.Y + first.Height)
                        overlap = true;
                }
            }

            window.Close();
        });

        services.CloseCollection();
        Assert.Equal(count, cells);
        Assert.True(minWidth > 0, $"Ancho de celda no positivo: {minWidth}.");
        Assert.True(minHeight > 0, $"Alto de celda no positivo: {minHeight}.");
        Assert.False(overlap, "Dos celdas del mosaico se solapan.");
    }

    private static BitmapSource Synthetic(int width, int height)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
