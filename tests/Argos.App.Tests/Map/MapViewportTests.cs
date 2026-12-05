using System.Windows;
using Argos.App.Map;
using Argos.Core.Geo;
using Xunit;

namespace Argos.App.Tests.Map;

/// <summary>Geometría del mapa (tarea 68): conversión, zoom anclado y encuadre, sin red ni pintura.</summary>
public class MapViewportTests
{
    [Fact]
    public void ScreenAndCoordinateRoundTrip()
    {
        var view = new MapViewport(800, 600);
        view.SetView(40.4168, -3.7038, 8);

        Point center = view.ScreenOf(40.4168, -3.7038);
        Assert.Equal(400, center.X, 6);
        Assert.Equal(300, center.Y, 6);

        var (lat, lon) = view.CoordinateOf(center.X, center.Y);
        Assert.Equal(40.4168, lat, 6);
        Assert.Equal(-3.7038, lon, 6);

        Point point = view.ScreenOf(41.0, -2.0);
        var (otherLat, otherLon) = view.CoordinateOf(point.X, point.Y);
        Assert.Equal(41.0, otherLat, 6);
        Assert.Equal(-2.0, otherLon, 6);
    }

    [Fact]
    public void ZoomAtKeepsTheCoordinateUnderTheCursor()
    {
        var view = new MapViewport(900, 600);
        view.SetView(40, -3, 7);
        var anchor = new Point(120, 480);
        var before = view.CoordinateOf(anchor.X, anchor.Y);

        view.ZoomAt(10.5, anchor);

        var after = view.CoordinateOf(anchor.X, anchor.Y);
        Assert.Equal(10.5, view.Zoom, 6);
        Assert.Equal(before.Lat, after.Lat, 6);
        Assert.Equal(before.Lon, after.Lon, 6);
    }

    [Fact]
    public void FitBoundsLeavesTheRectangleInsideWithPadding()
    {
        var view = new MapViewport(1000, 700);
        view.FitBounds(-12, 34, 6, 46, 80, 16);

        var (west, south, east, north) = view.Bounds();
        Assert.True(west <= -12);
        Assert.True(south <= 34);
        Assert.True(east >= 6);
        Assert.True(north >= 46);
        Assert.InRange(view.Zoom, MapViewport.ZoomMin, 16);
    }

    [Fact]
    public void ClampsZoomLatitudeAndWorldWidth()
    {
        var view = new MapViewport(1200, 600);
        view.SetView(90, 200, 40);

        Assert.Equal(WebMercator.MaxLat, view.CenterLat, 6);
        Assert.InRange(view.CenterLon, -180, 180);
        Assert.Equal(MapViewport.ZoomMax, view.Zoom);

        view.SetView(0, 0, MapViewport.ZoomMin);
        var (west, _, east, _) = view.Bounds();
        Assert.Equal(-180, west, 6);
        Assert.Equal(180, east, 6);
    }

    [Fact]
    public void PanMovesTheMapAndWrapsAtTheAntimeridian()
    {
        var view = new MapViewport(800, 600);
        view.SetView(0, 179, 6);

        view.PanBy(-400, 0);

        Assert.InRange(view.CenterLon, -180, 180);
        Assert.NotEqual(179, view.CenterLon);
    }
}
