using System.Globalization;
using System.IO;

namespace Argos.Core.Collections;

/// <summary>Consultas rápidas sobre una colección sin abrirla.</summary>
public static class CollectionProbe
{
    private const string BackupPattern = @"^argos-(\d{8})-(\d{6})\.db$";

    /// <summary>Indica si la colección ya tiene datos de Argos (`_argos\argos.db`).</summary>
    public static bool HasArgosData(string rootPath)
    {
        if (rootPath is null)
            throw new ArgumentNullException(nameof(rootPath));
        return File.Exists(ArgosDbPath(rootPath));
    }

    /// <summary>Copias de `argos.db`, la más reciente primero.</summary>
    public static IReadOnlyList<string> ListBackups(string rootPath)
    {
        if (rootPath is null)
            throw new ArgumentNullException(nameof(rootPath));
        return ListBackupEntries(rootPath).Select(entry => entry.Path).ToArray();
    }

    /// <summary>
    /// Restaura una copia sobre `argos.db` con la colección cerrada. Antes guarda el
    /// `argos.db` actual como `backups\argos-antes-de-restaurar-<fecha>.db`.
    /// </summary>
    public static void RestoreBackup(string rootPath, string backupFile)
    {
        if (rootPath is null)
            throw new ArgumentNullException(nameof(rootPath));
        if (backupFile is null)
            throw new ArgumentNullException(nameof(backupFile));
        if (!File.Exists(backupFile))
            throw new FileNotFoundException("No se encuentra la copia de seguridad que se quiere restaurar.", backupFile);

        string argosDir = Path.Combine(rootPath, "_argos");
        string dbPath = Path.Combine(argosDir, "argos.db");
        string backupsDir = Path.Combine(argosDir, "backups");
        Directory.CreateDirectory(backupsDir);

        if (File.Exists(dbPath))
        {
            string safety = Path.Combine(backupsDir,
                "argos-antes-de-restaurar-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".db");
            File.Copy(dbPath, safety, overwrite: true);
        }

        File.Copy(backupFile, dbPath, overwrite: true);
        DeleteIfExists(dbPath + "-wal");
        DeleteIfExists(dbPath + "-shm");
    }

    /// <summary>Entradas de copias con su fecha, de la más reciente a la más antigua.</summary>
    internal static IReadOnlyList<(string Path, DateTime Date)> ListBackupEntries(string rootPath)
    {
        string backupsDir = Path.Combine(rootPath, "_argos", "backups");
        if (!Directory.Exists(backupsDir))
            return Array.Empty<(string, DateTime)>();

        var entries = new List<(string Path, DateTime Date)>();
        foreach (string file in Directory.EnumerateFiles(backupsDir, "argos-*.db"))
        {
            var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(file), BackupPattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;

            if (DateTime.TryParseExact(match.Groups[1].Value + "-" + match.Groups[2].Value, "yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
                entries.Add((file, date));
        }

        return entries.OrderByDescending(entry => entry.Date).ToArray();
    }

    private static string ArgosDbPath(string rootPath) => Path.Combine(rootPath, "_argos", "argos.db");

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
