using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class RecordsTests
{
    [Fact]
    public void FolderIsImmutableAndValueComparable()
    {
        var a = new Folder(1, "ROL-001", null, "ROL-001", null, null, null);
        var b = new Folder(1, "ROL-001", null, "ROL-001", null, null, null);
        Assert.Equal(a, b);
        Assert.NotEqual(a, a with { Name = "Otro" });
    }

    [Fact]
    public void PhotoExposesContractFields()
    {
        var foto = new Photo(1, 2, "a.jpg", "ROL-001/a.jpg", 100, 0, "hash", 10, 20, 1, 0,
            null, 3, Pick.Accepted, ColorLabel.Red, null, null, null, false, 0);
        Assert.Equal(1, foto.Id);
        Assert.Equal(Pick.Accepted, foto.Pick);
        Assert.Equal(ColorLabel.Red, foto.Color);
    }

    [Fact]
    public void FaceUsesNormRectAsValue()
    {
        var cara = new Face(1, 2, new NormRect(0, 0, 0.5, 0.5), null, FaceState.Unconfirmed,
            FaceSource.Detector, 0.9, null, null, null, 0);
        Assert.Equal(FaceSource.Detector, cara.Source);
        Assert.Equal(0.5, cara.Rect.W);
    }
}
