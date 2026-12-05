using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Selección, tope, resolución de decodificación y cancelación de la vista previa (§8.2.5).</summary>
public class PreviewPanelViewModelTests
{
    private static AppServices NewServices(TempCollection tmp) =>
        new(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());

    private static BitmapSource Synthetic(int width, int height)
    {
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            new byte[width * height * 4], width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    [Fact]
    public void Show_SinglePhoto_ExposesTileAndFileNameAsTitle()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp));

        panel.Show(new[] { new PreviewItem(7, "IMG_0007.jpg") });

        PreviewTile tile = Assert.Single(panel.Tiles);
        Assert.Equal(7, tile.PhotoId);
        Assert.Equal("IMG_0007.jpg", panel.Title);
        Assert.False(panel.IsEmpty);
        Assert.False(panel.IsMultiple);
        Assert.Equal("Vista previa: IMG_0007.jpg", panel.AutomationName);
    }

    [Fact]
    public void Show_MultiplePhotos_ExposesTilesInSelectionOrder()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp));

        panel.Show(new[]
        {
            new PreviewItem(1, "a.jpg"),
            new PreviewItem(2, "b.jpg"),
            new PreviewItem(3, "c.jpg"),
        });

        Assert.Equal(new long[] { 1, 2, 3 }, panel.Tiles.Select(tile => tile.PhotoId).ToArray());
        Assert.Equal("3 fotos seleccionadas", panel.Title);
        Assert.True(panel.IsMultiple);
        Assert.StartsWith("Vista previa: 3 fotos", panel.AutomationName);

        panel.Show(new[] { new PreviewItem(9, "z.jpg") });
        Assert.Single(panel.Tiles);
        Assert.Equal("z.jpg", panel.Title);

        panel.Show(Array.Empty<PreviewItem>());
        Assert.Empty(panel.Tiles);
        Assert.True(panel.IsEmpty);
        Assert.Equal("Vista previa", panel.AutomationName);
    }

    [Fact]
    public void Show_MoreThanTheCap_KeepsFirstSixteenAndAnnouncesIt()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp));
        PreviewItem[] photos = Enumerable.Range(1, 20)
            .Select(id => new PreviewItem(id, $"f{id}.jpg")).ToArray();

        panel.Show(photos);

        Assert.Equal(PreviewPanelViewModel.MosaicMax, panel.Tiles.Count);
        Assert.Equal(1, panel.Tiles[0].PhotoId);
        Assert.Equal(16, panel.Tiles[^1].PhotoId);
        Assert.Equal("20 fotos seleccionadas · se ven 16", panel.Title);
        Assert.Equal(20, panel.Total);
    }

    [Theory]
    [InlineData(1, 800, 600, 1.0, 800)]
    [InlineData(4, 1000, 600, 1.0, 498)]
    [InlineData(4, 1000, 600, 2.0, 996)]
    public void Show_DecodesAtCellResolutionScaledByPixelsPerDip(
        int count, double width, double height, double pixelsPerDip, int expected)
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp))
        {
            SettleDelayOverride = TimeSpan.Zero,
            PixelsPerDip = pixelsPerDip,
        };
        var targets = new List<int>();
        panel.DecodeHook = (_, target, _) =>
        {
            targets.Add(target);
            return Task.FromResult<BitmapSource?>(null);
        };

        panel.SetCanvasSize(width, height);
        panel.Show(Enumerable.Range(1, count).Select(id => new PreviewItem(id, $"f{id}.jpg")).ToArray());

        Assert.Equal(count, targets.Count);
        Assert.All(targets, target => Assert.Equal(expected, target));
        panel.Dispose();
    }

    [Fact]
    public async Task Show_NewSelection_CancelsPreviousDecode()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp)) { SettleDelayOverride = TimeSpan.Zero };
        var firstToken = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        panel.DecodeHook = (_, _, token) =>
        {
            firstToken.TrySetResult(token);
            return gate.Task;
        };

        panel.SetCanvasSize(800, 600);
        panel.Show(new[] { new PreviewItem(1, "a.jpg") });
        CancellationToken token = await firstToken.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(token.IsCancellationRequested);

        panel.Show(new[] { new PreviewItem(2, "b.jpg") });

        Assert.True(token.IsCancellationRequested, "La decodificación de la selección anterior debería cancelarse.");
        gate.SetResult(null);
        panel.Dispose();
    }

    [Fact]
    public void Decode_FromBackgroundThread_MarshalsToInjectedDispatcher()
    {
        using var tmp = new TempCollection();
        StaPump.Run(dispatcher =>
        {
            var panel = new PreviewPanelViewModel(NewServices(tmp))
            {
                SettleDelayOverride = TimeSpan.Zero,
                Dispatcher = dispatcher,
            };
            panel.DecodeHook = (_, _, _) => Task.FromResult<BitmapSource?>(Synthetic(64, 48));
            panel.SetCanvasSize(400, 300);

            // La carga arranca en un hilo de fondo: la aplicación debe pasar por el despachador.
            var worker = new Thread(() => panel.Show(new[] { new PreviewItem(1, "a.jpg") }));
            worker.Start();
            worker.Join();

            Assert.Null(panel.Tiles[0].Image);
            Assert.True(StaPump.PumpUntil(dispatcher, () => panel.Tiles[0].Image is not null, TimeSpan.FromSeconds(5)),
                "La imagen no se aplicó en el hilo del despachador.");
            panel.Dispose();
        }, TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Show_SlowDecode_TurnsOnProgressIndicatorAfter500ms()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp)) { SettleDelayOverride = TimeSpan.Zero };
        var gate = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        panel.DecodeHook = (_, _, _) => gate.Task;

        panel.SetCanvasSize(400, 300);
        panel.Show(new[] { new PreviewItem(1, "a.jpg") });
        Assert.False(panel.IsBusy);

        await Task.Delay(700);
        Assert.True(panel.IsBusy, "Con una carga lenta debe encenderse el indicador pasados 500 ms.");

        gate.SetResult(Synthetic(64, 48));
        panel.Dispose();
    }

    [Fact]
    public void Tile_SharpImage_DoesNotChangeTheSizeOfTheThumbnail()
    {
        var tile = new PreviewTile(1, "a.jpg") { Width = 400, Height = 300 };
        tile.Thumbnail = Synthetic(100, 100);

        // La miniatura se escala a la celda.
        Assert.Equal(300, tile.ImageWidth);
        Assert.Equal(300, tile.ImageHeight);

        tile.Image = Synthetic(100, 100);

        // La imagen nítida no cambia el tamaño visible (tarea 77).
        Assert.Equal(300, tile.ImageWidth);
        Assert.Equal(300, tile.ImageHeight);
    }

    [Fact]
    public void Tile_SmallOriginal_FillsTheCellLikeItsThumbnail()
    {
        var tile = new PreviewTile(1, "escaneo.jpg") { Width = 300, Height = 300 };
        tile.Thumbnail = Synthetic(100, 100);

        // Un original más pequeño que la celda no encoge al llegar la imagen nítida (tarea 121).
        tile.Image = Synthetic(100, 100);

        Assert.Equal(300, tile.ImageWidth);
        Assert.Equal(300, tile.ImageHeight);
    }

    [Fact]
    public void Show_DecodedImageSmallerThanRequested_StillFillsTheCanvas()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp))
        {
            SettleDelayOverride = TimeSpan.Zero,
            ThumbnailHook = _ => Synthetic(100, 100),
            DecodeHook = (_, _, _) => Task.FromResult<BitmapSource?>(Synthetic(100, 100)),
        };
        panel.SetCanvasSize(400, 300);

        panel.Show(new[] { new PreviewItem(1, "a.jpg") });

        PreviewTile tile = Assert.Single(panel.Tiles);
        Assert.Equal(300, tile.ImageWidth);
        Assert.Equal(300, tile.ImageHeight);
        panel.Dispose();
    }

    [Theory]
    [InlineData(1, 400, 600, 3, 2)]
    [InlineData(4, 460, 600, 2, 1)]
    public void SetCanvasSize_GrowingWidth_ScalesThePhotosWithTheCell(
        int count, double width, double height, int imageWidth, int imageHeight)
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp));
        panel.Show(Enumerable.Range(1, count)
            .Select(id => new PreviewItem(id, $"f{id}.jpg"))
            .ToArray());

        // Una imagen ya cargada más pequeña que la celda no debe fijar el tamaño en pantalla.
        foreach (PreviewTile tile in panel.Tiles)
            tile.Image = Synthetic(imageWidth, imageHeight);

        panel.SetCanvasSize(width, height);
        double[] first = panel.Tiles.Select(tile => tile.ImageWidth).ToArray();
        double[] previous = first.ToArray();
        double[] previousCellWidth = panel.Tiles.Select(tile => tile.Width).ToArray();
        double[] previousCellHeight = panel.Tiles.Select(tile => tile.Height).ToArray();

        for (int step = 1; step <= 80; step++)
        {
            panel.SetCanvasSize(width + step, height);
            for (int index = 0; index < panel.Tiles.Count; index++)
            {
                PreviewTile tile = panel.Tiles[index];
                double delta = tile.ImageWidth - previous[index];
                Assert.True(delta >= -0.001, $"La foto {index} encogió {delta:0.###} px en el paso {step}.");
                Assert.True(delta <= 1.001, $"La foto {index} saltó {delta:0.###} px en el paso {step}.");
                previous[index] = tile.ImageWidth;

                double cellWidthDelta = tile.Width - previousCellWidth[index];
                double cellHeightDelta = tile.Height - previousCellHeight[index];
                Assert.True(cellWidthDelta >= -0.001, $"La celda {index} encogió {cellWidthDelta:0.###} px en el paso {step}.");
                Assert.True(cellWidthDelta <= 1.001, $"La celda {index} saltó {cellWidthDelta:0.###} px en el paso {step}.");
                Assert.InRange(cellHeightDelta, -0.001, 1.001);
                previousCellWidth[index] = tile.Width;
                previousCellHeight[index] = tile.Height;
            }
        }

        // Lo que delata el escalonado: la foto no acompaña el crecimiento de la celda.
        for (int index = 0; index < panel.Tiles.Count; index++)
            Assert.True(panel.Tiles[index].ImageWidth - first[index] > 5,
                $"La foto {index} no siguió a la celda: creció {panel.Tiles[index].ImageWidth - first[index]:0.###} px.");
        panel.Dispose();
    }

    [Fact]
    public void Show_DecodedImage_DoesNotChangeTheSizeOfTheThumbnail()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp))
        {
            SettleDelayOverride = TimeSpan.Zero,
            ThumbnailHook = _ => Synthetic(100, 100),
            // La nítida llega con los píxeles pedidos: no es el original entero.
            DecodeHook = (_, pixels, _) => Task.FromResult<BitmapSource?>(Synthetic(pixels, pixels)),
        };
        panel.SetCanvasSize(400, 300);

        panel.Show(new[] { new PreviewItem(1, "a.jpg") });

        PreviewTile tile = Assert.Single(panel.Tiles);
        Assert.NotNull(tile.Image);
        // La miniatura y la imagen nítida comparten rectángulo: la decodificación no salta.
        Assert.Equal(300, tile.ImageWidth);
        Assert.Equal(300, tile.ImageHeight);
        panel.Dispose();
    }

    [Fact]
    public void SetCanvasSize_AssignsNonOverlappingCells()
    {
        using var tmp = new TempCollection();
        var panel = new PreviewPanelViewModel(NewServices(tmp));
        panel.Show(new[]
        {
            new PreviewItem(1, "a.jpg"),
            new PreviewItem(2, "b.jpg"),
            new PreviewItem(3, "c.jpg"),
            new PreviewItem(4, "d.jpg"),
        });

        panel.SetCanvasSize(1000, 600);

        Assert.All(panel.Tiles, tile =>
        {
            Assert.True(tile.Width > 0);
            Assert.True(tile.Height > 0);
        });
        for (int a = 0; a < panel.Tiles.Count; a++)
            for (int b = a + 1; b < panel.Tiles.Count; b++)
                Assert.False(Overlaps(panel.Tiles[a], panel.Tiles[b]), $"Las celdas {a} y {b} se solapan.");
    }

    private static bool Overlaps(PreviewTile a, PreviewTile b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width &&
        a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
