using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Argos.Core.Geo;
using Xunit;

namespace Argos.Core.Tests.Geo;

public class ClusterIndexTests
{
    [Fact]
    public void HundredThousandPointsBuildQuicklyAndPartitionEveryZoom()
    {
        var random = new Random(42);
        var points = new List<GeoPoint>(100_000);
        for (int index = 0; index < 100_000; index++)
        {
            points.Add(new GeoPoint(index + 1, random.NextDouble() * 170 - 85, random.NextDouble() * 360 - 180, index));
        }

        var watch = Stopwatch.StartNew();
        var clusters = new ClusterIndex(points);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Construir el índice tardó {watch.Elapsed}.");
        Assert.Equal(100_000, clusters.Count);

        IReadOnlyList<GeoCluster> zoomZero = clusters.GetClusters(-180, -85, 180, 85, 0);
        Assert.InRange(zoomZero.Count, 1, 200);

        foreach (int zoom in new[] { 0, 5, 10, 19 })
        {
            int total = clusters.GetClusters(-180, -85, 180, 85, zoom).Sum(cluster => cluster.Count);
            Assert.Equal(100_000, total);
        }
    }

    [Fact]
    public void ThousandPhotosAtOnePointStayInASingleClusterAtEveryZoom()
    {
        var points = Enumerable.Range(1, 1000)
            .Select(id => new GeoPoint(id, 40.0, -3.0, id))
            .ToArray();
        var index = new ClusterIndex(points);

        long clusterId = 0;
        for (int zoom = 0; zoom <= 19; zoom++)
        {
            IReadOnlyList<GeoCluster> clusters = index.GetClusters(-180, -85, 180, 85, zoom);
            GeoCluster only = Assert.Single(clusters);
            Assert.Equal(1000, only.Count);
            Assert.False(only.IsSinglePhoto);
            Assert.Equal(1000, index.GetPhotoIds(only.ClusterId).Count);
            clusterId = only.ClusterId;
        }

        Assert.Equal(20, index.GetExpansionZoom(clusterId));
    }

    [Fact]
    public void EveryGroupOfAZoomIsContainedInOneGroupOfTheZoomBelow()
    {
        var random = new Random(7);
        var points = Enumerable.Range(1, 200)
            .Select(id => new GeoPoint(id, random.NextDouble() * 120 - 60, random.NextDouble() * 360 - 180, id))
            .ToArray();
        var index = new ClusterIndex(points, radiusPx: 60, minZoom: 0, maxZoom: 10);

        for (int zoom = 1; zoom <= 10; zoom++)
        {
            var parents = new Dictionary<long, HashSet<long>>();
            foreach (GeoCluster cluster in index.GetClusters(-180, -85, 180, 85, zoom - 1))
            {
                foreach (long photoId in index.GetPhotoIds(cluster.ClusterId))
                    parents[photoId] = index.GetPhotoIds(cluster.ClusterId).ToHashSet();
            }

            foreach (GeoCluster child in index.GetClusters(-180, -85, 180, 85, zoom))
            {
                IReadOnlyList<long> ids = index.GetPhotoIds(child.ClusterId);
                HashSet<long> parent = parents[ids[0]];
                Assert.All(ids, id => Assert.Contains(id, parent));
            }
        }
    }

    [Fact]
    public void DistinctPointsSeparateAtMaxZoom()
    {
        var points = new[]
        {
            new GeoPoint(1, 0, 0, 0),
            new GeoPoint(2, 0, 10, 0),
            new GeoPoint(3, 10, 0, 0),
            new GeoPoint(4, 10, 10, 0),
        };
        var index = new ClusterIndex(points);

        IReadOnlyList<GeoCluster> clusters = index.GetClusters(-180, -85, 180, 85, 19);

        Assert.Equal(4, clusters.Count);
        Assert.All(clusters, cluster => Assert.True(cluster.IsSinglePhoto));
    }

    [Fact]
    public void AntimeridianPointsAppearInTheCrossingRectangle()
    {
        var points = new[]
        {
            new GeoPoint(1, 0, 179.9, 0),
            new GeoPoint(2, 0, -179.9, 0),
        };
        var index = new ClusterIndex(points);

        IReadOnlyList<GeoCluster> clusters = index.GetClusters(170, -10, -170, 10, 10);

        Assert.Equal(2, clusters.Sum(cluster => cluster.Count));
        Assert.Equal(2, index.GetPhotoIdsIn(170, -10, -170, 10).Count);
    }

    [Fact]
    public void RepresentativePhotoIsTheHighestRankAndBoundsCoverTheGroup()
    {
        var points = new[]
        {
            new GeoPoint(1, 10, 20, 5),
            new GeoPoint(2, 10.01, 20.01, 50),
            new GeoPoint(3, 10.02, 20.02, 9),
        };
        var index = new ClusterIndex(points, radiusPx: 60, minZoom: 0, maxZoom: 19);

        IReadOnlyList<GeoCluster> clusters = index.GetClusters(-180, -85, 180, 85, 0);
        GeoCluster cluster = Assert.Single(clusters);

        Assert.Equal(2, cluster.RepresentativePhotoId);
        (double west, double south, double east, double north) = index.GetBounds(cluster.ClusterId);
        Assert.InRange(west, 19.9, 20.0);
        Assert.InRange(east, 20.0, 20.1);
        Assert.InRange(south, 9.9, 10.0);
        Assert.InRange(north, 10.0, 10.1);
    }


    [Fact]
    public void AntimeridianClusterKeepsCentroidAndBoundsAcrossTheDateLine()
    {
        var points = new[]
        {
            new GeoPoint(1, 0, 179.9, 10),
            new GeoPoint(2, 0, -179.9, 20),
        };
        var index = new ClusterIndex(points);

        GeoCluster cluster = Assert.Single(index.GetClusters(-180, -85, 180, 85, 0));
        Assert.Equal(2, cluster.Count);
        Assert.True(Math.Abs(cluster.Lon) > 179.8, $"Centroide en {cluster.Lon}");

        (double west, double south, double east, double north) = index.GetBounds(cluster.ClusterId);
        Assert.True(west > 179.8, $"Oeste en {west}");
        Assert.True(east < -179.8, $"Este en {east}");
        Assert.InRange(south, -0.001, 0.001);
        Assert.InRange(north, -0.001, 0.001);

        (double allWest, _, double allEast, _) = index.GetAllBounds()!.Value;
        Assert.True(allWest > 179.8);
        Assert.True(allEast < -179.8);
    }

    [Fact]
    public void EmptyIndexHasNoBounds()
    {
        var index = new ClusterIndex(Array.Empty<GeoPoint>());
        Assert.Equal(0, index.Count);
        Assert.Null(index.GetAllBounds());
        Assert.Empty(index.GetClusters(-180, -85, 180, 85, 0));
    }
}
