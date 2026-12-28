using System;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Collections;

public class CollectionProbeTests
{
    [Fact]
    public void HasArgosDataIsFalseBeforeOpenAndTrueAfter()
    {
        using var tmp = new TempDir();
        Assert.False(CollectionProbe.HasArgosData(tmp.Root));

        using (CollectionSession.Open(tmp.Root))
        {
            Assert.True(CollectionProbe.HasArgosData(tmp.Root));
        }
    }

    [Fact]
    public void ListBackupsReturnsNewestFirst()
    {
        using var tmp = new TempDir();
        DateTime today = DateTime.Today;
        CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-3));
        string newest = CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-1));
        string middle = CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-2));
        CollectionsTestSupport.WriteBackupFile(tmp.Root, today.AddDays(-9));

        var backups = CollectionProbe.ListBackups(tmp.Root);

        Assert.Equal(4, backups.Count);
        Assert.Equal(newest, backups[0]);
        Assert.Equal(middle, backups[1]);
    }

    [Fact]
    public void ListBackupsIgnoresRestoreSafetyCopies()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(CollectionsTestSupport.BackupsDir(tmp.Root));
        File.WriteAllBytes(Path.Combine(CollectionsTestSupport.BackupsDir(tmp.Root), "argos-antes-de-restaurar-20240101-000000.db"),
            new byte[] { 0 });

        Assert.Empty(CollectionProbe.ListBackups(tmp.Root));
    }
}
