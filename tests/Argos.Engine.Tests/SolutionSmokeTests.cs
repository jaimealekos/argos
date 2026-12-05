using Xunit;

namespace Argos.Engine.Tests;

public class SolutionSmokeTests
{
    [Fact]
    public void EngineAssemblyLoads()
    {
        Assert.NotNull(typeof(Argos.Engine.EngineAssembly).Assembly);
    }
}
