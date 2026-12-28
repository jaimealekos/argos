using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Scanning;

/// <summary>Reglas de qué carpetas y ficheros entran en un escaneo.</summary>
public sealed class ScanRules
{
    private readonly HashSet<string> _ignoredFolderNames;

    /// <summary>Crea las reglas con la lista de nombres de carpeta ignorados (sin distinguir mayúsculas).</summary>
    public ScanRules(IEnumerable<string> ignoredFolderNames)
    {
        ArgumentNullException.ThrowIfNull(ignoredFolderNames);
        _ignoredFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in ignoredFolderNames)
        {
            if (!string.IsNullOrWhiteSpace(name))
                _ignoredFolderNames.Add(name.Trim());
        }
    }

    /// <summary>Lee `settings.ignored_folder_names` de la base, separado por `;`.</summary>
    public static ScanRules FromCatalog(Catalog c)
    {
        ArgumentNullException.ThrowIfNull(c);
        string? value = c.GetSetting("ignored_folder_names");
        if (string.IsNullOrWhiteSpace(value))
            return new ScanRules(Array.Empty<string>());

        return new ScanRules(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Carpeta ignorada: empieza por `_` o `.`, o está en la lista configurada.</summary>
    public bool IsIgnoredFolder(string folderName)
    {
        if (string.IsNullOrEmpty(folderName))
            return false;
        if (folderName[0] == '_' || folderName[0] == '.')
            return true;
        return _ignoredFolderNames.Contains(folderName);
    }

    /// <summary>Fichero candidato: es una imagen admitida y no empieza por `.`. Los ficheros
    /// de sistema como `Thumbs.db` quedan fuera al no ser imágenes.</summary>
    public bool IsCandidateFile(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;
        if (fileName[0] == '.')
            return false;
        return MediaFormats.IsImage(fileName);
    }
}
