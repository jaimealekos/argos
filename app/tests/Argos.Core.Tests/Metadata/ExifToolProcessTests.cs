using System;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Metadata;
using Xunit;

namespace Argos.Core.Tests.Metadata;

public class ExifToolProcessTests
{
    [Fact]
    public async Task RealProcessRunsSeveralCommandsInSeries()
    {
        string exe = ExifToolTest.Require();
        await using var process = new ExifToolProcess(exe);

        string version = await process.ExecuteAsync(new[] { "-ver" }, CancellationToken.None);
        string again = await process.ExecuteAsync(new[] { "-ver" }, CancellationToken.None);

        Assert.Matches(@"^\d+\.\d+", version);
        Assert.Equal(version, again);
    }

    [Fact]
    public async Task RealProcessThrowsWithTheExifToolError()
    {
        string exe = ExifToolTest.Require();
        await using var process = new ExifToolProcess(exe);

        var error = await Assert.ThrowsAsync<ExifToolException>(() =>
            process.ExecuteAsync(new[] { "-json", "no-existe-de-verdad.jpg" }, CancellationToken.None));

        Assert.Contains("no-existe-de-verdad.jpg", error.Message);
        Assert.Contains("Error", error.Message);
    }

    [Fact]
    public async Task CancelledCommandRestartsTheProcess()
    {
        string exe = ExifToolTest.Require();
        await using var process = new ExifToolProcess(exe);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            process.ExecuteAsync(new[] { "-listx" }, cancel.Token));

        string version = await process.ExecuteAsync(new[] { "-ver" }, CancellationToken.None);
        Assert.Matches(@"^\d+\.\d+", version);
    }
}
