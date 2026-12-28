using System.IO;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class CollectionIdentityTests
{
    [Fact]
    public void ReadName_WithoutFile_ReturnsNull()
    {
        using var tmp = new TempDir();

        Assert.Null(CollectionIdentity.ReadName(tmp.Root));
    }

    [Fact]
    public void TryWriteName_CreatesArgosFolderAndIsReadBack()
    {
        using var tmp = new TempDir();

        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Ana Lema Ruiz"));

        Assert.Equal("Ana Lema Ruiz", CollectionIdentity.ReadName(tmp.Root));
        Assert.True(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root) + ".tmp"));
    }

    [Fact]
    public void TryWriteName_ReplacesTheStoredName()
    {
        using var tmp = new TempDir();
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Nombre viejo"));

        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Nombre nuevo"));

        Assert.Equal("Nombre nuevo", CollectionIdentity.ReadName(tmp.Root));
    }

    [Fact]
    public void ReadName_WithCorruptFile_ReturnsNull()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.GetDirectoryName(CollectionIdentity.FilePath(tmp.Root))!);
        File.WriteAllText(CollectionIdentity.FilePath(tmp.Root), "{ esto no es json");

        Assert.Null(CollectionIdentity.ReadName(tmp.Root));
    }

    [Fact]
    public void ReadName_WithBlankName_ReturnsNull()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.GetDirectoryName(CollectionIdentity.FilePath(tmp.Root))!);
        File.WriteAllText(CollectionIdentity.FilePath(tmp.Root), "{ \"name\": \"   \" }");

        Assert.Null(CollectionIdentity.ReadName(tmp.Root));
    }

    [Fact]
    public void TryWriteName_WhenTheFileCannotBeWritten_ReturnsFalseWithoutThrowing()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(CollectionIdentity.FilePath(tmp.Root));

        Assert.False(CollectionIdentity.TryWriteName(tmp.Root, "Nombre"));
    }

    [Fact]
    public void TryWriteName_WithBlankName_Throws()
    {
        using var tmp = new TempDir();

        Assert.Throws<ArgumentException>(() => CollectionIdentity.TryWriteName(tmp.Root, "   "));
    }
}
