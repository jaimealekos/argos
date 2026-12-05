using System.IO;

namespace Argos.Core.Metadata;

/// <summary>Busca el ejecutable de ExifTool por los sitios habituales de la aplicación.</summary>
public static class ExifToolLocator
{
    private const string DigiKamPath = @"C:\Program Files\digiKam\exiftool.exe";
    private const string ExeName = "exiftool.exe";

    /// <summary>
    /// Orden: ruta configurada (si existe) → `exiftool\exiftool.exe` junto a Argos.exe →
    /// instalación de digiKam → `exiftool.exe` en PATH. Null si no encuentra ninguno.
    /// </summary>
    public static string? Find(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return Path.GetFullPath(configuredPath);

        string besideApp = Path.Combine(AppContext.BaseDirectory, "exiftool", ExeName);
        if (File.Exists(besideApp))
            return besideApp;

        if (File.Exists(DigiKamPath))
            return DigiKamPath;

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim(), ExeName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // Una entrada del PATH mal formada no debe impedir seguir buscando.
            }
        }

        return null;
    }
}
