using Xunit;

namespace Argos.App.Tests;

public class SolutionSmokeTests
{
    [Fact]
    public void AppAssemblyLoads()
    {
        Assert.NotNull(typeof(Argos.App.App).Assembly);
    }
}
