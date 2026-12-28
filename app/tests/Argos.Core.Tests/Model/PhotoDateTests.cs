using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class PhotoDateTests
{
    [Fact]
    public void FromExifConvertsValidDate()
    {
        Assert.Equal("1989-08-11T13:00:00", PhotoDate.FromExif("1989:08:11 13:00:00"));
    }

    [Fact]
    public void FromExifReturnsNullForEmptyDate()
    {
        Assert.Null(PhotoDate.FromExif("0000:00:00 00:00:00"));
        Assert.Null(PhotoDate.FromExif(""));
        Assert.Null(PhotoDate.FromExif(null));
    }

    [Fact]
    public void FromExifReturnsNullForInvalidDate()
    {
        Assert.Null(PhotoDate.FromExif("1989:13:40 99:00:00"));
        Assert.Null(PhotoDate.FromExif("no es una fecha"));
    }

    [Fact]
    public void YearExtractsYear()
    {
        Assert.Equal(1989, PhotoDate.Year("1989-08-11T13:00:00"));
        Assert.Null(PhotoDate.Year(""));
        Assert.Null(PhotoDate.Year(null));
    }
}
