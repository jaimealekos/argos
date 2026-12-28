using System;
using System.IO;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class RelPathTests
{
    [Fact]
    public void NormalizeConvertsBackslashesAndTrimsEdges()
    {
        Assert.Equal("ROL-001/a.jpg", RelPath.Normalize("\\ROL-001\\a.jpg"));
        Assert.Equal("a/b", RelPath.Normalize("a//b/"));
        Assert.Equal("a/b", RelPath.Normalize("/a/b/"));
    }

    [Fact]
    public void NormalizeRejectsParentTraversal()
    {
        Assert.Throws<ArgumentException>(() => RelPath.Normalize("../x"));
        Assert.Throws<ArgumentException>(() => RelPath.Normalize("a/../b"));
    }

    [Fact]
    public void NormalizeRejectsAbsolutePath()
    {
        Assert.Throws<ArgumentException>(() => RelPath.Normalize(@"E:\Fotos"));
    }

    [Fact]
    public void FromAbsoluteIgnoresRootCase()
    {
        Assert.Equal("ROL-001/A.JPG", RelPath.FromAbsolute(@"E:\Fotos", @"E:\fotos\ROL-001\A.JPG"));
    }

    [Fact]
    public void FromAbsoluteThrowsWhenNotUnderRoot()
    {
        var error = Assert.Throws<ArgumentException>(
            () => RelPath.FromAbsolute(@"E:\Fotos", @"D:\Otra\x.jpg"));
        Assert.Contains(@"E:\Fotos", error.Message);
        Assert.Contains(@"D:\Otra\x.jpg", error.Message);
    }

    [Fact]
    public void ToAbsoluteUsesWindowsSeparators()
    {
        var expected = Path.Combine(@"E:\Fotos", "ROL-001" + Path.DirectorySeparatorChar + "a.jpg");
        Assert.Equal(expected, RelPath.ToAbsolute(@"E:\Fotos", "ROL-001/a.jpg"));
    }

    [Fact]
    public void ToAbsoluteNormalizesLeadingSlash()
    {
        Assert.Equal(Path.Combine(@"E:\Fotos", "x"), RelPath.ToAbsolute(@"E:\Fotos", "/x"));
    }

    [Fact]
    public void ToAbsoluteThrowsOnAbsoluteRelative()
    {
        Assert.Throws<ArgumentException>(() => RelPath.ToAbsolute(@"E:\Fotos", @"E:\Fotos\ROL-001\a.jpg"));
    }

    [Fact]
    public void ToAbsoluteThrowsOnParentTraversal()
    {
        Assert.Throws<ArgumentException>(() => RelPath.ToAbsolute(@"E:\Fotos", "../x"));
    }

    [Fact]
    public void ParentReturnsEmptyAtRoot()
    {
        Assert.Equal("a/b", RelPath.Parent("a/b/c.jpg"));
        Assert.Equal("", RelPath.Parent("a.jpg"));
        Assert.Equal("", RelPath.Parent(""));
    }

    [Fact]
    public void FileNameReturnsLastSegment()
    {
        Assert.Equal("c.jpg", RelPath.FileName("a/b/c.jpg"));
        Assert.Equal("c.jpg", RelPath.FileName("c.jpg"));
        Assert.Equal("", RelPath.FileName(""));
    }
}
