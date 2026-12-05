using Argos.App.People;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.People;

/// <summary>Textos de la ficha de persona (docs/DISENO.md §8.4).</summary>
public class PersonCardTests
{
    [Theory]
    [InlineData(1958, 2019, "de 1958 a 2019")]
    [InlineData(1968, 1968, "en 1968")]
    [InlineData(null, null, null)]
    public void YearsText_UsesTheDesignWording(int? first, int? last, string? expected)
    {
        var card = new PersonCard(new PersonSummary(1, "Carlos", 1, first, last, null));

        Assert.Equal(expected, card.YearsText);
    }

    [Theory]
    [InlineData("Carlos Lema", "CL")]
    [InlineData("María de la Concepción Lema Ruiz y Fernández de Castro", "MC")]
    [InlineData("Ana", "A")]
    [InlineData("de la y", "")]
    public void Initials_SkipParticlesAndUseTheFirstTwoWords(string name, string expected)
    {
        var card = new PersonCard(new PersonSummary(1, name, 1, null, null, null));

        Assert.Equal(expected, card.Initials);
    }

    [Fact]
    public void AccessibleName_JoinsNamePhotosAndYears()
    {
        var card = new PersonCard(new PersonSummary(1, "Carlos Lema", 1234, 1958, 2019, null));

        Assert.Equal("Carlos Lema, 1.234 fotos, de 1958 a 2019", card.AccessibleName);
    }
}
