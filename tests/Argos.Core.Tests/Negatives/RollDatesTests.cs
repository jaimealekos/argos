using Argos.Core.Model;
using Argos.Core.Negatives;
using Xunit;

namespace Argos.Core.Tests.Negatives;

public class RollDatesTests
{
    [Theory]
    [InlineData("25/05/78", 1978, 5, 25, DatePrecision.Day)]
    [InlineData("25/05/1978", 1978, 5, 25, DatePrecision.Day)]
    [InlineData("1978-05-25", 1978, 5, 25, DatePrecision.Day)]
    [InlineData("05/1978", 1978, 5, 0, DatePrecision.Month)]
    [InlineData("1978", 1978, 0, 0, DatePrecision.Year)]
    public void ItReadsEveryFormatOfTheContract(string text, int year, int month, int day, DatePrecision precision)
    {
        Assert.Equal(new RollDate(year, month, day, precision), RollDates.TryParse(text));
    }

    [Theory]
    [InlineData("01/01/00", 2000)]
    [InlineData("01/01/29", 2029)]
    [InlineData("01/01/30", 1930)]
    [InlineData("01/01/99", 1999)]
    public void TwoDigitYearsGoToTheNearestCentury(string text, int year)
    {
        Assert.Equal(year, RollDates.TryParse(text)?.Year);
    }

    [Theory]
    [InlineData("¿antes del viaje?")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("31/02/1978")]
    [InlineData("1978-13-01")]
    [InlineData("1978-02-30")]
    [InlineData("1978.05.25")]
    [InlineData("05/25/1978")]
    public void UnreadableOrInvalidTextIsNotApplicable(string text)
    {
        Assert.Null(RollDates.TryParse(text));
    }

    [Fact]
    public void NullTextIsNotApplicable()
    {
        Assert.Null(RollDates.TryParse(null));
    }

    [Fact]
    public void ItFallsBackToTheFinishedDateWhenLoadedIsUnreadable()
    {
        Assert.Equal(RollDates.TryParse("25/05/78"), RollDates.TryParse("sin fecha", "25/05/78"));
        Assert.Null(RollDates.TryParse("sin fecha", "¿tampoco?"));
    }

    [Fact]
    public void ItWritesTakenWithIsoPrecision()
    {
        Assert.Equal("1978-05-25T00:00:00", new RollDate(1978, 5, 25, DatePrecision.Day).ToTaken());
        Assert.Equal("1978-05-01T00:00:00", new RollDate(1978, 5, 0, DatePrecision.Month).ToTaken());
        Assert.Equal("1978-01-01T00:00:00", new RollDate(1978, 0, 0, DatePrecision.Year).ToTaken());
    }

    [Fact]
    public void ItSelectsUndatedAndYearOnlyPhotosOfTheSameYear()
    {
        var photos = new[]
        {
            new RollPhotoDate(1, null),                              // sin fecha: se pone
            new RollPhotoDate(2, "1978-01-01T00:00:00"),             // solo año, coincide
            new RollPhotoDate(3, "1978-01-01 00:00:00"),             // solo año con espacio, coincide
            new RollPhotoDate(4, "1979-01-01T00:00:00"),             // solo año, otro año: no
            new RollPhotoDate(5, "1978-05-25T00:00:00"),             // fecha completa: nunca
            new RollPhotoDate(6, "1978-01-01T12:00:00"),             // fecha completa con hora: nunca
            new RollPhotoDate(7, "sin fecha legible"),               // ilegible = sin fecha
        };

        RollDateSelection selection = RollDates.Select(new RollDate(1978, 5, 25, DatePrecision.Day), photos);

        Assert.Equal(new long[] { 1, 2, 3, 7 }, selection.PhotoIds);
        Assert.Equal(2, selection.FullDateCount);
    }

    [Fact]
    public void AYearOnlyRollSelectsTheSamePhotosAndWritesTheYearConvention()
    {
        var photos = new[]
        {
            new RollPhotoDate(1, null),
            new RollPhotoDate(2, "1978-01-01T00:00:00"),
            new RollPhotoDate(3, "1978-05-25T00:00:00"),
        };

        RollDate rollDate = RollDates.TryParse("1978")!.Value;
        RollDateSelection selection = RollDates.Select(rollDate, photos);

        Assert.Equal(new long[] { 1, 2 }, selection.PhotoIds);
        Assert.Equal(1, selection.FullDateCount);
        Assert.Equal("1978-01-01T00:00:00", rollDate.ToTaken());
    }

    [Fact]
    public void NullPhotoListThrows()
    {
        Assert.Throws<System.ArgumentNullException>(() =>
            RollDates.Select(new RollDate(1978, 5, 25, DatePrecision.Day), null!));
    }
}
