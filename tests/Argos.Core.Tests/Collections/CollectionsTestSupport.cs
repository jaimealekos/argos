using System;
using System.IO;
using System.Text.Json;
using Argos.Core.Collections;

namespace Argos.Core.Tests.Collections;

/// <summary>Utilidades compartidas por las pruebas del módulo guardia.</summary>
internal static class CollectionsTestSupport
{
    public static string ArgosDir(string root) => Path.Combine(root, "_argos");

    public static string LockPath(string root) => Path.Combine(ArgosDir(root), "argos.lock");

    public static string BackupsDir(string root) => Path.Combine(ArgosDir(root), "backups");

    public static void WriteLockFile(string root, LockInfo info)
    {
        Directory.CreateDirectory(ArgosDir(root));
        File.WriteAllText(LockPath(root), JsonSerializer.Serialize(info));
    }

    public static string WriteBackupFile(string root, DateTime when)
    {
        Directory.CreateDirectory(BackupsDir(root));
        string path = Path.Combine(BackupsDir(root), $"argos-{when:yyyyMMdd}-{when:HHmmss}.db");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        return path;
    }
}
