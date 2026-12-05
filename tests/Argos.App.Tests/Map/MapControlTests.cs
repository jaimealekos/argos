using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Map;
using Argos.Core.Geo;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>
/// Control del mapa (tarea 68): los grupos se recalculan al desplazarse al mismo zoom, como mucho
/// cada 100 ms durante el gesto y en cuanto el mapa se queda quieto.
/// </summary>
public class MapControlTests
{
    [Theory]
    [InlineData(Key.Up, 1, 0)]
    [InlineData(Key.Down, -1, 0)]
    [InlineData(Key.Right, 0, 1)]
    [InlineData(Key.Left, 0, -1)]
    public void ArrowsMoveTheViewTowardsTheirCardinalPoint(Key key, int latSign, int lonSign)
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            control.Viewport.SetView(40, -3, 6);

            control.PanTowards(MapControl.ArrowDirection(key), 96);

            Assert.Equal(latSign, Math.Sign(Math.Round(control.Viewport.CenterLat - 40, 6)));
            Assert.Equal(lonSign, Math.Sign(Math.Round(control.Viewport.CenterLon + 3, 6)));
        });
    }

    [Fact]
    public void PanningAtTheSameZoomRefreshesTheMarkers()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            SetIndex(control);

            Assert.DoesNotContain(control.Markers, marker => marker.Cluster.Lon > 50);

            now = now.AddMilliseconds(200);
            control.PanForTest(-18_204, 0);

            Assert.Contains(control.Markers, marker => marker.Cluster.Lon > 50);
        });
    }

    [Fact]
    public void SettledRefreshesTheMarkersEvenInsideTheGestureThrottle()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            SetIndex(control);

            now = now.AddMilliseconds(50);
            control.PanForTest(-18_204, 0);
            Assert.DoesNotContain(control.Markers, marker => marker.Cluster.Lon > 50);

            control.SettleForTest();
            Assert.Contains(control.Markers, marker => marker.Cluster.Lon > 50);
        });
    }

    [Fact]
    public void MarkersOfANewZoomLevelWaitForTheirThumbnailBeforePainting()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.CachedThumbnail = _ => null;
            SetClusteredIndex(control);

            control.RestoreView(0, 0, 2);

            MapMarker marker = Assert.Single(control.Markers);
            Assert.Equal(DateTime.MinValue, marker.BornAt);
            Assert.False(MapControl.IsMarkerPaintableForTest(marker));

            BitmapSource photo = CreateBitmap();
            now = now.AddMilliseconds(10);
            control.DeliverThumbnailForTest(marker, photo);

            Assert.True(MapControl.IsMarkerPaintableForTest(marker));
            Assert.Same(photo, marker.Photo);
            Assert.Equal(now, marker.BornAt);
            Assert.Equal(0, marker.Opacity);
        });
    }

    [Fact]
    public void MarkersThatEnterWhilePanningAtTheSameZoomAreBornOpaque()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            SetIndex(control);

            now = now.AddMilliseconds(200);
            control.PanForTest(-18_204, 0);

            MapMarker marker = control.Markers.Single(item => item.Cluster.Lon > 50);
            Assert.False(marker.EnteringWithFade);
            Assert.Equal(DateTime.MinValue, marker.BornAt);
            Assert.Equal(1, marker.Opacity);
        });
    }

    [Fact]
    public void CachedThumbnailsAreAssignedWithoutWaitingForTheDispatcher()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            BitmapSource photo = CreateBitmap();
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.CachedThumbnail = _ => photo;
            SetClusteredIndex(control);

            control.RestoreView(0, 0, 2);

            MapMarker marker = Assert.Single(control.Markers);
            Assert.Same(photo, marker.Photo);
            Assert.True(marker.EnteringWithFade);
            Assert.Equal(now, marker.BornAt);
            Assert.True(MapControl.IsMarkerPaintableForTest(marker));
        });
    }

    [Fact]
    public void MissingTileIsCoveredByTheChildrenOfTheNextZoomInTheirQuarters()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            BitmapSource tile = CreateBitmap();
            control.SeedTileForTest(3, 0, 0, tile);
            control.SeedTileForTest(3, 1, 0, tile);
            control.SeedTileForTest(3, 0, 1, tile);
            control.SeedTileForTest(3, 1, 1, tile);
            var destinations = new List<Rect>();
            control.TileDrawnForTest = destinations.Add;

            bool exact = control.DrawTileForTest(2, 0, 0, new Rect(0, 0, 256, 256), out bool drawn);

            Assert.False(exact);
            Assert.True(drawn);
            Assert.Equal(new[]
            {
                new Rect(0, 0, 129, 129),
                new Rect(128, 0, 129, 129),
                new Rect(0, 128, 129, 129),
                new Rect(128, 128, 129, 129),
            }, destinations);
        });
    }

    [Fact]
    public void NewMarkersAtTheSameZoomAreNotPaintedUntilTheirThumbnailArrives()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.CachedThumbnail = _ => null;
            SetIndex(control);

            now = now.AddMilliseconds(200);
            control.PanForTest(-18_204, 0);

            MapMarker marker = control.Markers.Single(item => item.Cluster.Lon > 50);
            Assert.False(MapControl.IsMarkerPaintableForTest(marker));

            BitmapSource photo = CreateBitmap();
            control.DeliverThumbnailForTest(marker, photo);

            Assert.True(MapControl.IsMarkerPaintableForTest(marker));
            Assert.Equal(DateTime.MinValue, marker.BornAt);
            Assert.Equal(1, marker.Opacity);
        });
    }

    [Fact]
    public void MarkersWithoutThumbnailLoadingFallBackToTheFailedSlot()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);

            Assert.NotEmpty(control.Markers);
            Assert.All(control.Markers, marker =>
            {
                Assert.True(marker.PhotoFailed);
                Assert.True(MapControl.IsMarkerPaintableForTest(marker));
            });
        });
    }

    [Fact]
    public void ZoomingInRequestsTheTilesOfTheNewZoomAlthoughTheParentIsLoaded()
    {
        // Tarea 70: con la tesela de zoom 2 en memoria, al acercar se pintaba ampliada y la del
        // zoom nuevo no se pedía nunca: el mapa se quedaba sin detalle.
        string cache = Path.Combine(Path.GetTempPath(), "argos-maptest-" + Guid.NewGuid().ToString("N"));
        var handler = new RecordingTileHandler();
        try
        {
            RunOnSta(() =>
            {
                MapControl control = CreateControl();
                SetIndex(control);
                control.Tiles = new TileStore(
                    new TileSource("prueba", "https://teselas.invalid/{z}/{x}/{y}.png", [], 16, "prueba"),
                    cache, 64L * 1024 * 1024, handler);
                control.Measure(new Size(900, 600));
                control.Arrange(new Rect(0, 0, 900, 600));

                control.Viewport.SetView(0, 0, 2);
                RenderUntil(control, () => handler.Zooms.Contains(2) && control.HasTiles);

                control.Viewport.SetView(0, 0, 5);
                RenderUntil(control, () => handler.Zooms.Contains(5));
            });
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }

        Assert.Contains(5, handler.Zooms);
    }

    [Fact]
    public void ZoomsAboveTheBaseLevelRequestTilesFromTheDetailStore()
    {
        string cache = Path.Combine(Path.GetTempPath(), "argos-maptest-" + Guid.NewGuid().ToString("N"));
        var baseHandler = new RecordingTileHandler();
        var detailHandler = new RecordingTileHandler();
        try
        {
            RunOnSta(() =>
            {
                MapControl control = CreateControl();
                SetIndex(control);
                control.Tiles = new TileStore(
                    new TileSource("base", "https://base.invalid/{z}/{x}/{y}.png", [], 16, "prueba"),
                    cache, 64L * 1024 * 1024, baseHandler);
                control.DetailTiles = new TileStore(
                    new TileSource("detalle", "https://detalle.invalid/{z}/{x}/{y}.png", [], 19, "prueba"),
                    cache, 64L * 1024 * 1024, detailHandler);
                control.Measure(new Size(900, 600));
                control.Arrange(new Rect(0, 0, 900, 600));

                control.Viewport.SetView(0, 0, 18);
                RenderUntil(control, () => detailHandler.Zooms.Contains(18));
            });
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }

        Assert.Contains(18, detailHandler.Zooms);
        Assert.DoesNotContain(18, baseHandler.Zooms);
    }

    [Fact]
    public void FailedDetailTileRequestsAndDrawsTheCanvasParent()
    {
        string cache = Path.Combine(Path.GetTempPath(), "argos-maptest-" + Guid.NewGuid().ToString("N"));
        var baseHandler = new RecordingTileHandler();
        var detailHandler = new RecordingTileHandler(fail: true);
        try
        {
            RunOnSta(() =>
            {
                MapControl control = CreateControl();
                SetIndex(control);
                control.Tiles = new TileStore(
                    new TileSource("base", "https://base.invalid/{z}/{x}/{y}.png", [], 16, "prueba"),
                    cache, 64L * 1024 * 1024, baseHandler);
                control.DetailTiles = new TileStore(
                    new TileSource("detalle", "https://detalle.invalid/{z}/{x}/{y}.png", [], 19, "prueba"),
                    cache, 64L * 1024 * 1024, detailHandler);
                control.Measure(new Size(900, 600));
                control.Arrange(new Rect(0, 0, 900, 600));

                control.Viewport.SetView(0, 0, 18);
                RenderUntil(control, () => baseHandler.Zooms.Contains(16) && control.HasTiles);
            });
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }

        Assert.Contains(16, baseHandler.Zooms);
        Assert.DoesNotContain(16, detailHandler.Zooms);
    }

    [Fact]
    public void DecodeAppliesTheDarkRecolorAndFreezesTheBitmap()
    {
        RunOnSta(() =>
        {
            BitmapSource? decoded = MapControl.Decode(EncodedTile(237), TileRecolor.DarkCanvas);

            Assert.NotNull(decoded);
            Assert.True(decoded!.IsFrozen);
            var pixel = new byte[4];
            decoded.CopyPixels(pixel, 4, 0);
            Assert.Equal(72, pixel[0]);
            Assert.Equal(72, pixel[1]);
            Assert.Equal(72, pixel[2]);
            Assert.Equal(255, pixel[3]);
        });
    }

    [Fact]
    public void FractionalZoomRoundsTheTileLevelUp()
    {
        string cache = Path.Combine(Path.GetTempPath(), "argos-maptest-" + Guid.NewGuid().ToString("N"));
        var handler = new RecordingTileHandler();
        try
        {
            RunOnSta(() =>
            {
                MapControl control = CreateControl();
                SetIndex(control);
                control.Tiles = new TileStore(
                    new TileSource("prueba", "https://teselas.invalid/{z}/{x}/{y}.png", [], 19, "prueba"),
                    cache, 64L * 1024 * 1024, handler);
                control.Measure(new Size(900, 600));
                control.Arrange(new Rect(0, 0, 900, 600));

                control.Viewport.SetView(0, 0, 10.3);
                RenderUntil(control, () => handler.Zooms.Contains(11));
            });
        }
        finally
        {
            if (Directory.Exists(cache))
                Directory.Delete(cache, recursive: true);
        }

        Assert.Contains(11, handler.Zooms);
        Assert.DoesNotContain(10, handler.Zooms);
    }

    [Fact]
    public void WheelZoomEasesByElapsedTimeNotByFrameCount()
    {
        RunOnSta(() =>
        {
            MapControl smooth = CreateControl();
            MapControl coarse = CreateControl();
            smooth.ZoomByWheelForTest(240, new Point(450, 300));
            coarse.ZoomByWheelForTest(240, new Point(450, 300));

            TimeSpan smoothTime = TimeSpan.Zero;
            smooth.AdvanceFrameForTest(smoothTime);
            AdvanceFrames(smooth, ref smoothTime, 10, 16);

            TimeSpan coarseTime = TimeSpan.Zero;
            coarse.AdvanceFrameForTest(coarseTime);
            AdvanceFrames(coarse, ref coarseTime, 5, 32);

            Assert.Equal(smooth.Viewport.Zoom, coarse.Viewport.Zoom, 6);
            Assert.InRange(smooth.Viewport.Zoom, 8.01, 8.99);

            FinishAnimations(smooth, ref smoothTime);
            FinishAnimations(coarse, ref coarseTime);
        });
    }

    [Fact]
    public void ASlowFrameIsClampedToTheMaximumFrameTime()
    {
        RunOnSta(() =>
        {
            MapControl slow = CreateControl();
            MapControl fast = CreateControl();
            slow.ZoomByWheelForTest(240, new Point(450, 300));
            fast.ZoomByWheelForTest(240, new Point(450, 300));

            TimeSpan slowTime = TimeSpan.Zero;
            slow.AdvanceFrameForTest(slowTime);
            slowTime = TimeSpan.FromSeconds(1);
            slow.AdvanceFrameForTest(slowTime);

            TimeSpan fastTime = TimeSpan.Zero;
            fast.AdvanceFrameForTest(fastTime);
            fastTime = TimeSpan.FromMilliseconds(50);
            fast.AdvanceFrameForTest(fastTime);

            Assert.Equal(slow.Viewport.Zoom, fast.Viewport.Zoom, 9);

            FinishAnimations(slow, ref slowTime);
            FinishAnimations(fast, ref fastTime);
        });
    }

    [Fact]
    public void ARepeatedRenderingInstantDoesNotFireViewportChangedAgain()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            int changes = 0;
            control.ViewportChanged += (_, _) => changes++;
            control.ZoomByWheelForTest(120, new Point(450, 300));

            TimeSpan time = TimeSpan.Zero;
            control.AdvanceFrameForTest(time);
            AdvanceFrames(control, ref time, 1, 16);
            int changesAfterFrames = changes;
            double once = control.Viewport.Zoom;

            control.AdvanceFrameForTest(time);
            Assert.Equal(changesAfterFrames, changes);
            Assert.Equal(once, control.Viewport.Zoom);

            FinishAnimations(control, ref time);
            control.SettleForTest();
        });
    }

    [Fact]
    public void ANewWheelGestureCancelsThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.RestoreView(40, -3, 8);
            Assert.True(control.HasPendingSettleForTest);

            control.ZoomByWheelForTest(120, new Point(450, 300));

            Assert.False(control.HasPendingSettleForTest);
            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);
        });
    }

    [Fact]
    public void FlyToCancelsThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.RestoreView(40, -3, 8);
            Assert.True(control.HasPendingSettleForTest);

            control.FitAll();

            Assert.False(control.HasPendingSettleForTest);
            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);
            control.SettleForTest();
        });
    }

    [Fact]
    public void WheelZoomSchedulesTheSettleAndStopsRenderingWhenItFinishes()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            control.ZoomByWheelForTest(120, new Point(450, 300));

            Assert.True(control.IsRenderingForTest);
            Assert.False(control.HasPendingSettleForTest);

            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);

            Assert.False(control.IsRenderingForTest);
            Assert.True(control.HasPendingSettleForTest);
            control.SettleForTest();
        });
    }

    [Fact]
    public void PendingSettleSurvivesAZoomThatEndsWhileAMarkerFadeIsRunning()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.CachedThumbnail = _ => CreateBitmap();
            SetClusteredIndex(control);
            control.RestoreView(0, 0, 2);
            Assert.True(control.IsAnimatingForTest);

            control.ZoomByWheelForTest(120, new Point(450, 300));
            TimeSpan time = TimeSpan.Zero;
            AdvanceFrames(control, ref time, 40, 16);

            Assert.Equal(2.5, control.Viewport.Zoom, 6);
            Assert.True(control.IsAnimatingForTest);
            Assert.True(control.HasPendingSettleForTest);

            now = now.AddSeconds(1);
            for (int index = 0; index < 200; index++)
            {
                AdvanceFrames(control, ref time, 1, 16);
                if (!control.IsAnimatingForTest)
                    break;
            }

            Assert.False(control.IsRenderingForTest);
            control.SettleForTest();
        });
    }

    [Fact]
    public void FlyStopsRenderingWhenItFinishes()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.RestoreView(40, -3, 8);
            control.SettleForTest();

            control.FitAll();
            Assert.True(control.IsRenderingForTest);

            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);

            Assert.False(control.IsRenderingForTest);
            control.SettleForTest();
        });
    }

    [Fact]
    public void MarkerFadeStopsRenderingWhenItFinishes()
    {
        RunOnSta(() =>
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            MapControl control = CreateControl();
            control.Clock = () => now;
            control.CachedThumbnail = _ => CreateBitmap();
            SetClusteredIndex(control);
            control.RestoreView(0, 0, 2);

            Assert.True(control.IsRenderingForTest);
            Assert.True(control.IsAnimatingForTest);

            TimeSpan time = TimeSpan.Zero;
            for (int index = 0; index < 200 && control.IsAnimatingForTest; index++)
            {
                now = now.AddMilliseconds(16);
                AdvanceFrames(control, ref time, 1, 16);
            }

            Assert.False(control.IsAnimatingForTest);
            Assert.False(control.IsRenderingForTest);
            control.SettleForTest();
        });
    }

    [Fact]
    public void ClickWithoutDragRestoresThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.ZoomByWheelForTest(120, new Point(450, 300));
            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);
            Assert.True(control.HasPendingSettleForTest);

            RaiseMouseDown(control);
            Assert.False(control.HasPendingSettleForTest);
            RaiseMouseUp(control);

            Assert.True(control.HasPendingSettleForTest);
            control.SettleForTest();
        });
    }

    [Fact]
    public void KeysThatDoNotMoveKeepThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.RestoreView(40, -3, 8);
            Assert.True(control.HasPendingSettleForTest);

            PressKey(control, Key.Escape);
            Assert.True(control.HasPendingSettleForTest);

            PressKey(control, Key.Enter);
            Assert.True(control.HasPendingSettleForTest);

            control.SettleForTest();
        });
    }

    [Fact]
    public void HomeWithoutIndexKeepsThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            control.RestoreView(40, -3, 8);
            Assert.True(control.HasPendingSettleForTest);

            PressKey(control, Key.Home);
            Assert.True(control.HasPendingSettleForTest);

            control.SettleForTest();
        });
    }

    [Fact]
    public void HomeWithIndexCancelsThePendingSettle()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            SetIndex(control);
            control.RestoreView(40, -3, 8);
            Assert.True(control.HasPendingSettleForTest);

            PressKey(control, Key.Home);
            Assert.False(control.HasPendingSettleForTest);

            TimeSpan time = TimeSpan.Zero;
            FinishAnimations(control, ref time);
            control.SettleForTest();
        });
    }

    [Fact]
    public void UnloadedStopsRenderingAndLetsTheWheelWorkAgain()
    {
        RunOnSta(() =>
        {
            MapControl control = CreateControl();
            control.ZoomByWheelForTest(120, new Point(450, 300));
            Assert.True(control.IsRenderingForTest);

            control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.False(control.IsRenderingForTest);
            Assert.False(control.IsAnimatingForTest);

            double before = control.Viewport.Zoom;
            control.ZoomByWheelForTest(120, new Point(450, 300));
            Assert.True(control.IsRenderingForTest);

            TimeSpan time = TimeSpan.Zero;
            AdvanceFrames(control, ref time, 5, 16);
            Assert.True(control.Viewport.Zoom > before);

            FinishAnimations(control, ref time);
            control.SettleForTest();
        });
    }

    private static MapControl CreateControl()
    {
        var control = new MapControl();
        control.Viewport.Resize(900, 600);
        control.Viewport.SetView(0, 0, 8);
        return control;
    }

    private static void RaiseMouseDown(MapControl control) => control.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseDownEvent,
        });

    private static void RaiseMouseUp(MapControl control) => control.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseUpEvent,
        });

    private static void PressKey(MapControl control, Key key) => control.KeyDownForTest(key);

    private static void AdvanceFrames(MapControl control, ref TimeSpan time, int frames, int milliseconds)
    {
        for (int index = 0; index < frames; index++)
        {
            time += TimeSpan.FromMilliseconds(milliseconds);
            control.AdvanceFrameForTest(time);
        }
    }

    // Las animaciones acaban solas con el reloj de composición; aquí se consumen para que el
    // control deje de estar suscrito a Rendering antes de que termine la prueba.
    private static void FinishAnimations(MapControl control, ref TimeSpan time)
    {
        for (int index = 0; index < 200 && control.IsAnimatingForTest; index++)
            AdvanceFrames(control, ref time, 1, 16);
        Assert.False(control.IsAnimatingForTest);
    }

    private static void SetIndex(MapControl control) => control.Index = new ClusterIndex(new[]
    {
        new GeoPoint(1, 0, 0, 0),
        new GeoPoint(2, 0, 100, 0),
    });

    // Dos fotos separadas al zoom 8 y fundidas en un solo grupo al alejar al zoom 2.
    private static void SetClusteredIndex(MapControl control) => control.Index = new ClusterIndex(new[]
    {
        new GeoPoint(1, 0, 0, 0),
        new GeoPoint(2, 0, 2, 0),
    });

    private static BitmapSource CreateBitmap()
    {
        BitmapSource bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 0, 255 }, 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] EncodedTile(byte gray)
    {
        BitmapSource bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { gray, gray, gray, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    // Pinta el control y deja correr el despachador hasta que se cumple la condición (o 10 s).
    private static void RenderUntil(MapControl control, Func<bool> done)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < limit)
        {
            var target = new RenderTargetBitmap(900, 600, 96, 96, PixelFormats.Pbgra32);
            target.Render(control);
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background,
                (sender, _) => { ((DispatcherTimer)sender!).Stop(); frame.Continue = false; }, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private sealed class RecordingTileHandler : HttpMessageHandler
    {
        private static readonly byte[] Tile = CreateTile();
        private readonly bool _fail;

        public RecordingTileHandler(bool fail = false) => _fail = fail;

        public ConcurrentBag<int> Zooms { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string[] parts = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            Zooms.Add(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture));
            if (_fail)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Tile) });
        }

        private static byte[] CreateTile()
        {
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
    }
}
