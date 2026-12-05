using System.IO;

namespace Argos.Core.Collections;

/// <summary>Distingue una unidad de red (UNC o `DriveType.Network`) de una unidad local.</summary>
public static class DriveKind
{
    /// <summary>Indica si la ruta está en una unidad de red. En caso de duda, local.</summary>
    public static bool IsNetwork(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return true;

        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return false;

            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
