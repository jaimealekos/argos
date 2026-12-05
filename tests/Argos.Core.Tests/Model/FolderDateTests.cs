using System.Globalization;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class FolderDateTests
{
    [Fact]
    public void TryParseDetectsMonth()
    {
        var date = FolderDate.TryParse("1992.02.00 Boda");
        Assert.NotNull(date);
        Assert.Equal(new FolderDate(1992, 2, 0, DatePrecision.Month), date.Value);
    }

    [Fact]
    public void TryParseDetectsYear()
    {
        var date = FolderDate.TryParse("1992.00.00 Navidad");
        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Year, date.Value.Precision);
        Assert.Equal(1992, date.Value.Year);
    }

    [Fact]
    public void TryParseDetectsDay()
    {
        var date = FolderDate.TryParse("1992.02.14");
        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Day, date.Value.Precision);
    }

    [Theory]
    [InlineData("1992.13.00")]
    [InlineData("ROL-001")]
    [InlineData("1992.02.30")]
    [InlineData("1992.02")]
    [InlineData("1992.02.0012")]   // dígito pegado tras el prefijo
    [InlineData("0000.00.00")]     // año 0
    [InlineData("١٩٩٢.٠٢.٠٠")]     // dígitos no ASCII
    public void TryParseReturnsNullForInvalidInput(string input)
    {
        Assert.Null(FolderDate.TryParse(input));
    }

    [Fact]
    public void SortKeyPadsWithZeros()
    {
        Assert.Equal("1992-02-00", new FolderDate(1992, 2, 0, DatePrecision.Month).SortKey);
        Assert.Equal("1992-02-14", new FolderDate(1992, 2, 14, DatePrecision.Day).SortKey);
        Assert.Equal("1992-00-00", new FolderDate(1992, 0, 0, DatePrecision.Year).SortKey);
    }

    [Fact]
    public void ToDisplayInSpanish()
    {
        var culture = new CultureInfo("es-ES");
        Assert.Equal("14 de febrero de 1992", new FolderDate(1992, 2, 14, DatePrecision.Day).ToDisplay(culture));
        Assert.Equal("febrero de 1992", new FolderDate(1992, 2, 0, DatePrecision.Month).ToDisplay(culture));
        Assert.Equal("1992", new FolderDate(1992, 0, 0, DatePrecision.Year).ToDisplay(culture));
    }
}
