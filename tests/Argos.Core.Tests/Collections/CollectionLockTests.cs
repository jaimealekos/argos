using System;
using System.IO;
using System.Text.Json;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class CollectionLockTests
{
    [Fact]
    public void SecondAcquireWhileFirstAliveFailsAndReportsHolder()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);

        using var first = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(first);

        CollectionLock? second = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out LockInfo? holder);
        Assert.Null(second);
        Assert.NotNull(holder);
        Assert.Equal(Environment.MachineName, holder!.Machine);
        Assert.Equal(Environment.ProcessId, holder.ProcessId);
    }

    [Fact]
    public void DisposeReleasesLockForNextAcquire()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);

        var first = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(first);
        first!.Dispose();

        using var second = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(second);
    }

    [Fact]
    public void HeartbeatAdvancesTheStoredTime()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);
        string path = Path.Combine(argosDir, "argos.lock");

        using var acquired = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(acquired);

        DateTime before = ReadInfo(path).HeartbeatUtc;
        acquired!.Heartbeat();
        DateTime after = ReadInfo(path).HeartbeatUtc;

        Assert.True(after >= before);
    }

    [Fact]
    public void InvalidLockFileIsTreatedAsStale()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);
        Directory.CreateDirectory(argosDir);
        File.WriteAllText(Path.Combine(argosDir, "argos.lock"), "{ no es json }");

        using var acquired = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(acquired);
    }

    [Fact]
    public void DisposeDoesNotDeleteALockTakenOverByAnotherProcess()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);

        var acquired = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(acquired);

        CollectionsTestSupport.WriteLockFile(tmp.Root, new LockInfo("OTRO-EQUIPO", 123, DateTime.UtcNow, DateTime.UtcNow));
        acquired!.Dispose();

        Assert.True(File.Exists(CollectionsTestSupport.LockPath(tmp.Root)));
        Assert.Equal("OTRO-EQUIPO", ReadInfo(CollectionsTestSupport.LockPath(tmp.Root)).Machine);
    }

    [Fact]
    public void IsHeldByAnotherWithForeignRecentHeartbeatIsTrue()
    {
        using var tmp = new TempDir();
        CollectionsTestSupport.WriteLockFile(tmp.Root,
            new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow));

        Assert.True(CollectionLock.IsHeldByAnother(
            CollectionsTestSupport.ArgosDir(tmp.Root), TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void IsHeldByAnotherWithStaleForeignLockIsFalse()
    {
        using var tmp = new TempDir();
        CollectionsTestSupport.WriteLockFile(tmp.Root,
            new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(-1)));

        Assert.False(CollectionLock.IsHeldByAnother(
            CollectionsTestSupport.ArgosDir(tmp.Root), TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void IsHeldByAnotherIgnoresThisProcessLockAndMissingFile()
    {
        using var tmp = new TempDir();
        string argosDir = CollectionsTestSupport.ArgosDir(tmp.Root);

        Assert.False(CollectionLock.IsHeldByAnother(argosDir, TimeSpan.FromMinutes(10)));

        using var acquired = CollectionLock.TryAcquire(argosDir, TimeSpan.FromMinutes(10), out _);
        Assert.NotNull(acquired);
        Assert.False(CollectionLock.IsHeldByAnother(argosDir, TimeSpan.FromMinutes(10)));
    }

    private static LockInfo ReadInfo(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<LockInfo>(stream)!;
    }
}
