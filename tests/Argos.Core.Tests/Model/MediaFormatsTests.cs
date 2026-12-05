using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class MediaFormatsTests
{
    [Fact]
    public void IsImageAcceptsRawAndRejectsXmp()
    {
        Assert.True(MediaFormats.IsImage("x.ARW"));
        Assert.True(MediaFormats.IsImage("foto.jpg"));
        Assert.False(MediaFormats.IsImage("x.xmp"));
    }

    [Fact]
    public void IsRawAcceptsOnlyRaw()
    {
        Assert.True(MediaFormats.IsRaw("x.arw"));
        Assert.False(MediaFormats.IsRaw("foto.jpg"));
    }

    [Fact]
    public void ExtensionsContainExpectedValues()
    {
        Assert.Equal(12, MediaFormats.ImageExtensions.Count);
        Assert.Equal(10, MediaFormats.RawExtensions.Count);
        Assert.Contains(".heic", MediaFormats.ImageExtensions);
        Assert.Contains(".cr3", MediaFormats.RawExtensions);
    }
}
