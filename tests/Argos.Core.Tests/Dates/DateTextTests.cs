using System.Globalization;
using Argos.Core.Dates;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Dates;

/// <summary>Texto de fecha según su precisión, en castellano (docs/DISENO.md §3, tarea 28).</summary>
public class DateTextTests
{
    private static readonly CultureInfo Spanish = new("es-ES");

    [Fact]
    public void Format_Day_UsesLowercaseMonthAndNoLeadingZero()
    {
        Assert.Equal("1 de enero de 1990", DateText.Format(DatePrecision.Day, 1990, 1, 1, Spanish));
        Assert.Equal("9 de agosto de 1989", DateText.Format(DatePrecision.Day, 1989, 8, 9, Spanish));
    }

    [Fact]
    public void Format_Month_OmitsTheDay()
    {
        Assert.Equal("enero de 1990", DateText.Format(DatePrecision.Month, 1990, 1, 0, Spanish));
    }

    [Fact]
    public void Format_Year_PadsToFourDigits()
    {
        Assert.Equal("1990", DateText.Format(DatePrecision.Year, 1990, 0, 0, Spanish));
        Assert.Equal("0089", DateText.Format(DatePrecision.Year, 89, 0, 0, Spanish));
    }

    [Fact]
    public void Format_Unknown_ReturnsNull()
    {
        Assert.Null(DateText.Format(DatePrecision.Unknown, 1990, 1, 1, Spanish));
    }

    [Theory]
    [InlineData(DatePrecision.Day, 1990, 0, 0)]    // sin mes
    [InlineData(DatePrecision.Day, 1990, 13, 1)]   // mes fuera de rango
    [InlineData(DatePrecision.Day, 1990, 2, 30)]   // día inexistente
    [InlineData(DatePrecision.Day, 1990, 1, 0)]    // día cero
    [InlineData(DatePrecision.Month, 1990, 0, 0)]  // mes cero
    [InlineData(DatePrecision.Month, 0, 1, 0)]     // año cero
    [InlineData(DatePrecision.Year, 0, 0, 0)]      // año cero
    public void Format_InvalidValues_ReturnNull(DatePrecision precision, int year, int month, int day)
    {
        Assert.Null(DateText.Format(precision, year, month, day, Spanish));
    }

    [Fact]
    public void Format_LeapDay_IsValid()
    {
        Assert.Equal("29 de febrero de 1992", DateText.Format(DatePrecision.Day, 1992, 2, 29, Spanish));
        Assert.Null(DateText.Format(DatePrecision.Day, 1991, 2, 29, Spanish));
    }
}
