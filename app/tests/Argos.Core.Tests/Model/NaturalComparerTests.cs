using System;
using System.Linq;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class NaturalComparerTests
{
    [Fact]
    public void SortsNumbersByValue()
    {
        var input = new[] { "ROL-10", "ROL-2", "ROL-012A", "rol-1" };
        var sorted = input.OrderBy(x => x, NaturalComparer.Instance).ToArray();
        Assert.Equal(new[] { "rol-1", "ROL-2", "ROL-10", "ROL-012A" }, sorted);
    }

    [Fact]
    public void BreaksTiesByAlphabeticSuffix()
    {
        Assert.True(NaturalComparer.Instance.Compare("ROL-012A", "ROL-012B") < 0);
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        Assert.Equal(0, NaturalComparer.Instance.Compare("abc", "ABC"));
    }

    [Fact]
    public void ComparesLongNumbersWithoutOverflow()
    {
        var longNumber = new string('9', 40);
        var other = new string('9', 39) + "8";
        Assert.True(NaturalComparer.Instance.Compare(longNumber, other) > 0);
    }

    [Fact]
    public void SortsNullsBeforeValues()
    {
        Assert.True(NaturalComparer.Instance.Compare(null, "a") < 0);
        Assert.True(NaturalComparer.Instance.Compare("a", null) > 0);
        Assert.Equal(0, NaturalComparer.Instance.Compare(null, null));
    }
}
