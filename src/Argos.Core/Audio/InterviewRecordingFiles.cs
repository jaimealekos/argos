using System.Globalization;
using System.IO;

namespace Argos.Core.Audio;

/// <summary>Nombre y fecha de comienzo de los ficheros de una grabación de entrevista.</summary>
public static class InterviewRecordingFiles
{
    /// <summary>
    /// Fecha local de comienzo de la grabación a partir del nombre del WAV. Un nombre con sufijo
    /// `_bis`, `_bis2`… se reduce a su marca original.
    /// </summary>
    public static DateTime RecordingStart(string wavPath)
    {
        ArgumentNullException.ThrowIfNull(wavPath);

        string name = Path.GetFileNameWithoutExtension(wavPath);
        int bis = name.IndexOf("_bis", StringComparison.OrdinalIgnoreCase);
        if (bis > 0)
            name = name[..bis];

        if (DateTime.TryParseExact(name, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out DateTime parsed))
        {
            return DateTime.SpecifyKind(parsed, DateTimeKind.Local);
        }

        return File.GetLastWriteTime(wavPath);
    }
}
