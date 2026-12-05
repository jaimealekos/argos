using System.IO;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Tarea 116: la marca de colección de negativos vive en collection.json junto al nombre.</summary>
public class CollectionNegativesTests
{
    [Fact]
    public void ItWritesAndReadsTheNegativesFlag()
    {
        using var tmp = new TempDir();

        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, true));

        Assert.True(CollectionIdentity.ReadNegatives(tmp.Root));
        Assert.True(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
    }

    [Fact]
    public void ItKeepsTheNegativesFlagWhenTheNameIsWritten()
    {
        using var tmp = new TempDir();
        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, true));

        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Película"));

        Assert.Equal("Película", CollectionIdentity.ReadName(tmp.Root));
        Assert.True(CollectionIdentity.ReadNegatives(tmp.Root));
    }

    [Fact]
    public void ItKeepsTheNameWhenTheNegativesFlagIsWritten()
    {
        using var tmp = new TempDir();
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Película"));

        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, true));

        Assert.Equal("Película", CollectionIdentity.ReadName(tmp.Root));
        Assert.True(CollectionIdentity.ReadNegatives(tmp.Root));
    }

    [Fact]
    public void WithoutFileOrWithACorruptFileItIsNotANegativesCollection()
    {
        using var tmp = new TempDir();
        Assert.False(CollectionIdentity.ReadNegatives(tmp.Root));

        Directory.CreateDirectory(Path.GetDirectoryName(CollectionIdentity.FilePath(tmp.Root))!);
        File.WriteAllText(CollectionIdentity.FilePath(tmp.Root), "{ roto");

        Assert.False(CollectionIdentity.ReadNegatives(tmp.Root));
    }
}
