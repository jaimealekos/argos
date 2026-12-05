using Argos.Core.Geo;
using Xunit;

namespace Argos.Core.Tests.Geo;

/// <summary>Orígenes de teselas por defecto (tareas 70 y 73).</summary>
public class TileSourceTests
{
    [Fact]
    public void DarkSourceHasAStreetDetailLayerForTheClosestZooms()
    {
        AssertDetail(TileSource.Dark, "esri-street-dark", TileRecolor.DarkCanvas);
    }

    [Fact]
    public void LightSourceHasItsOwnStreetDetailLayer()
    {
        AssertDetail(TileSource.Light, "esri-street-light", TileRecolor.LightCanvas);
    }

    private static void AssertDetail(TileSource source, string name, TileRecolor recolor)
    {
        Assert.Equal(16, source.MaxZoom);
        Assert.NotNull(source.Labels);
        TileSource detail = Assert.IsType<TileSource>(source.Detail);
        Assert.Equal(name, detail.Name);
        Assert.Equal(19, detail.MaxZoom);
        Assert.Equal(recolor, detail.Recolor);
        Assert.Null(detail.Labels);
        Assert.Contains("World_Street_Map", detail.UrlTemplate);
        Assert.Contains("USGS", detail.Attribution);
        Assert.Equal("9eafd300d61393184a4abc1d458564cfd1cd9b6f9c4e9c74687045c0a0e5b858",
            Assert.Single(detail.WarningHashes));
        Assert.Empty(source.WarningHashes);
    }
}
