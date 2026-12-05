using System.Globalization;
using Argos.Core.Dates;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Dates;

/// <summary>Fecha efectiva de una foto: EXIF y, si falta, la del nombre de la carpeta (tarea 28).</summary>
public class EffectiveDateTests
{
    private static readonly CultureInfo Spanish = new("es-ES");

    [Fact]
    public void Resolve_ExifWinsOverFolderDate()
    {
        EffectiveDate? date = EffectiveDate.Resolve("1989-08-11T13:00:00", "1992.02.00 Nieve");

        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Day, date!.Value.Precision);
        Assert.Equal("11 de agosto de 1989", date.Value.ToText(Spanish));
    }

    [Fact]
    public void Resolve_WithoutExif_UsesFolderPrecision()
    {
        EffectiveDate? day = EffectiveDate.Resolve(null, "1989.08.11 Playa");
        EffectiveDate? month = EffectiveDate.Resolve(null, "1992.02.00 Nieve");
        EffectiveDate? year = EffectiveDate.Resolve(null, "1992.00.00 Navidad");

        Assert.Equal("11 de agosto de 1989", day!.Value.ToText(Spanish));
        Assert.Equal("febrero de 1992", month!.Value.ToText(Spanish));
        Assert.Equal("1992", year!.Value.ToText(Spanish));
    }

    [Fact]
    public void Resolve_UsesDeepestDatedFolder()
    {
        EffectiveDate? date = EffectiveDate.Resolve(null, "Caja 2/1988.03.00 Bodas/ROL-010");

        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Month, date!.Value.Precision);
        Assert.Equal("marzo de 1988", date.Value.ToText(Spanish));
    }

    [Fact]
    public void Resolve_UnreadableExif_FallsBackToFolder()
    {
        EffectiveDate? date = EffectiveDate.Resolve("no es una fecha", "1992.02.00 Nieve");

        Assert.Equal("febrero de 1992", date!.Value.ToText(Spanish));
    }

    [Fact]
    public void Resolve_WithoutAnyDate_ReturnsNull()
    {
        Assert.Null(EffectiveDate.Resolve(null, "Caja 2"));
        Assert.Null(EffectiveDate.Resolve("  ", "Caja 2"));
        Assert.Null(EffectiveDate.Resolve(null, null));
    }

    [Fact]
    public void FromTaken_JanuaryFirstAtMidnight_MeansYearOnly()
    {
        EffectiveDate? date = EffectiveDate.FromTaken("1978-01-01T00:00:00");

        Assert.NotNull(date);
        Assert.Equal(1978, date!.Value.Year);
        Assert.Equal(0, date.Value.Month);
        Assert.Equal(0, date.Value.Day);
        Assert.Equal(DatePrecision.Year, date.Value.Precision);
        Assert.Equal("1978", date.Value.ToText(Spanish));
    }

    [Theory]
    [InlineData("1978-01-01T10:30:00")]
    [InlineData("1978-09-01T00:00:00")]
    public void FromTaken_OtherDates_KeepDayPrecision(string taken)
    {
        EffectiveDate? date = EffectiveDate.FromTaken(taken);

        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Day, date!.Value.Precision);
    }

    [Fact]
    public void FromTaken_UnreadableOrMissing_ReturnsNull()
    {
        Assert.Null(EffectiveDate.FromTaken(null));
        Assert.Null(EffectiveDate.FromTaken("  "));
        Assert.Null(EffectiveDate.FromTaken("no es una fecha"));
    }

    [Fact]
    public void Resolve_YearOnlyExif_DoesNotFallBackToFolder()
    {
        EffectiveDate? date = EffectiveDate.Resolve("1978-01-01T00:00:00", "1992.02.00 Nieve");

        Assert.NotNull(date);
        Assert.Equal(DatePrecision.Year, date!.Value.Precision);
        Assert.Equal("1978", date.Value.ToText(Spanish));
    }
}
