using System.IO;
using Argos.Core.Imaging;
using Xunit;

namespace Argos.Core.Tests.Imaging;

public class ContentHashTests
{
    [Fact]
    public void EqualForIdenticalFiles()
    {
        using var tmp = new TempDir();
        byte[] data = new byte[200_000];
        new Random(42).NextBytes(data);

        string a = Path.Combine(tmp.Root, "a.bin");
        string b = Path.Combine(tmp.Root, "b.bin");
        File.WriteAllBytes(a, data);
        File.WriteAllBytes(b, data);

        Assert.Equal(ContentHash.Compute(a), ContentHash.Compute(b));
    }

    [Fact]
    public void ChangesWhenLastByteChanges()
    {
        using var tmp = new TempDir();
        byte[] data = new byte[200_000];
        new Random(7).NextBytes(data);

        string a = Path.Combine(tmp.Root, "a.bin");
        string b = Path.Combine(tmp.Root, "b.bin");
        File.WriteAllBytes(a, data);
        data[^1] ^= 0xFF;
        File.WriteAllBytes(b, data);

        Assert.NotEqual(ContentHash.Compute(a), ContentHash.Compute(b));
    }

    [Fact]
    public void WorksForSmallFile()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "pequeno.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });

        string hash = ContentHash.Compute(path);

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }
}
