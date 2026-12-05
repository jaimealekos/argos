using Xunit;

namespace Argos.Core.Tests;

public class SolutionSmokeTests
{
    [Fact]
    public void CoreAssemblyLoads()
    {
        Assert.NotNull(typeof(Argos.Core.Model.Pick).Assembly);
    }
}
