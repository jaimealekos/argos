using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class DriveKindTests
{
    [Theory]
    [InlineData(@"\\servidor\recurso\fotos")]
    [InlineData("//servidor/recurso/fotos")]
    public void UncPathsAreNetwork(string path)
    {
        Assert.True(DriveKind.IsNetwork(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPathsAreNotNetwork(string path)
    {
        Assert.False(DriveKind.IsNetwork(path));
    }

    [Fact]
    public void LocalTempPathIsNotNetwork()
    {
        using var tmp = new TempDir();
        Assert.False(DriveKind.IsNetwork(tmp.Root));
    }
}
