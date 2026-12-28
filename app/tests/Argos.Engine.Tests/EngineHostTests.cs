using System.IO;
using Argos.Engine.Faces;
using Argos.Engine.Imaging;
using Xunit;

namespace Argos.Engine.Tests;

public class EngineHostTests
{
    [Fact]
    public void DesplazarUnaCaraMueveCajaYPuntos()
    {
        var face = new RawFace(1, 2, 3, 4, 0.5f, [10, 20, 30, 40, 50, 60, 70, 80, 90, 100]);

        var moved = EngineHost.OffsetFace(face, 5, 7);

        Assert.Equal(6f, moved.X1);
        Assert.Equal(9f, moved.Y1);
        Assert.Equal(8f, moved.X2);
        Assert.Equal(11f, moved.Y2);
        Assert.Equal(15f, moved.Landmarks[0]);
        Assert.Equal(27f, moved.Landmarks[1]);
        Assert.Equal(95f, moved.Landmarks[8]);
        Assert.Equal(107f, moved.Landmarks[9]);
    }

    [Fact]
    public void RedecodificaLaRegionAmpliadaParaCarasPequenas()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"argos-region-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = TestSupport.CreateJpeg(Path.Combine(directory, "grande.jpg"), 3000, 1000);
            var reduced = EngineImage.Load(path, 1, 2048);
            var face = new RawFace(900, 300, 950, 350, 0.9f, [910, 315, 940, 315, 925, 330, 915, 345, 935, 345]);

            var (region, landmarks) = EngineHost.PrepareAlignment(path, 1, reduced, face, 50, 50, 112);

            Assert.True(region.Width > 50, $"La región debe venir de resolución completa (era {region.Width}).");
            Assert.True(region.Height > 50, $"La región debe venir de resolución completa (era {region.Height}).");
            for (var i = 0; i < landmarks.Length; i++)
            {
                var limit = i % 2 == 0 ? region.Width : region.Height;
                Assert.InRange(landmarks[i], 0, limit);
            }

            var (same, _) = EngineHost.PrepareAlignment(path, 1, reduced, face, 200, 200, 112);
            Assert.Same(reduced, same);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
