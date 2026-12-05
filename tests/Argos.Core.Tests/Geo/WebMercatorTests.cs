using System;
using Argos.Core.Geo;
using Xunit;

namespace Argos.Core.Tests.Geo;

public class WebMercatorTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(40.4168, -3.7038)]
    [InlineData(-33.45, 151.21)]
    [InlineData(85.05112878, 179.999)]
    [InlineData(-85.05112878, -179.999)]
    public void RoundTripKeepsCoordinates(double lat, double lon)
    {
        (double x, double y) = WebMercator.ToWorld(lat, lon);
        (double backLat, double backLon) = WebMercator.FromWorld(x, y);

        Assert.InRange(backLat, lat - 1e-9, lat + 1e-9);
        Assert.InRange(backLon, lon - 1e-9, lon + 1e-9);
    }

    [Fact]
    public void WorldCoordinatesStayInRange()
    {
        (double x, double y) = WebMercator.ToWorld(0, 180);
        Assert.InRange(x, 0, 1);
        Assert.InRange(y, 0, 1);
        (double westX, _) = WebMercator.ToWorld(0, -180);
        Assert.InRange(westX, 0, 1);
    }

    [Fact]
    public void LatitudeOutsideTheProjectionIsClamped()
    {
        (double x, double y) = WebMercator.ToWorld(90, 0);
        (double lat, _) = WebMercator.FromWorld(x, y);
        Assert.Equal(WebMercator.MaxLat, lat, 6);

        (x, y) = WebMercator.ToWorld(-90, 0);
        (lat, _) = WebMercator.FromWorld(x, y);
        Assert.Equal(-WebMercator.MaxLat, lat, 6);
    }
}
