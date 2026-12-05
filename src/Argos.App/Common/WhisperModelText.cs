using System.Globalization;
using Argos.Core.Audio;

namespace Argos.App.Common;

/// <summary>
/// Textos de la descarga del modelo de voz, compartidos por los Ajustes, la barra de estado y el
/// aviso de Notas de audio (tarea 167).
/// </summary>
internal static class WhisperModelText
{
    private const double BytesPerMegabyte = 1_000_000;
    private const double BytesPerGigabyte = 1_000_000_000;
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Estado sin modelo instalado.</summary>
    public const string NotInstalled =
        "No instalado. Las notas de audio se guardan igual; para transcribirlas hace falta el modelo " +
        "Whisper large-v3 (3,1 GB, se descarga una vez).";

    /// <summary>Verificación de la huella del fichero descargado.</summary>
    public const string Verifying = "Comprobando el fichero…";

    /// <summary>Aviso de la pantalla Notas de audio cuando faltan el modelo y hay notas pendientes.</summary>
    public const string MissingModelNotice =
        "Para transcribir estas notas hace falta el modelo Whisper large-v3 (3,1 GB). Se descarga una vez.";

    /// <summary>Texto de estado de la sección de Ajustes.</summary>
    public static string Status(WhisperModelStatus status)
    {
        return status.State switch
        {
            WhisperModelState.NotInstalled => NotInstalled,
            WhisperModelState.Installed => string.IsNullOrWhiteSpace(status.Error)
                ? $"Instalado en {status.InstalledPath}."
                : status.Error,
            WhisperModelState.Downloading => Downloading(status),
            WhisperModelState.Verifying => Verifying,
            WhisperModelState.Failed => string.IsNullOrWhiteSpace(status.Error)
                ? "No se pudo descargar el modelo de voz. Puedes reintentarlo."
                : status.Error,
            _ => NotInstalled,
        };
    }

    /// <summary>Texto de la barra de estado mientras baja el modelo.</summary>
    public static string StatusBar(WhisperModelStatus status) =>
        $"Descargando Whisper · {Percent(status)} %{RemainingSuffix(status.Remaining)}";

    /// <summary>Aviso de la barra de estado con las notas que esperan al modelo.</summary>
    public static string MissingPending(int count) =>
        $"{count} {(count == 1 ? "nota" : "notas")} sin transcribir · descarga el modelo de voz";

    /// <summary>«Descargando · 1,2 de 3,1 GB · 12 MB/s · quedan unos 3 min».</summary>
    private static string Downloading(WhisperModelStatus status)
    {
        bool gigabytes = status.BytesTotal >= BytesPerGigabyte;
        double unit = gigabytes ? BytesPerGigabyte : BytesPerMegabyte;
        string name = gigabytes ? "GB" : "MB";
        string done = Format(status.BytesDone / unit);
        string total = Format(status.BytesTotal / unit);
        return $"Descargando · {done} de {total} {name} · {Speed(status.BytesPerSecond)}" +
            RemainingSuffix(status.Remaining);
    }

    private static int Percent(WhisperModelStatus status)
    {
        if (status.BytesTotal <= 0)
            return 0;
        return (int)Math.Round(Math.Clamp((double)status.BytesDone / status.BytesTotal, 0, 1) * 100);
    }

    private static string Format(double value) => value.ToString("0.0", Spanish);

    private static string Speed(double bytesPerSecond) =>
        (Math.Max(0, bytesPerSecond) / BytesPerMegabyte).ToString("0.#", Spanish) + " MB/s";

    private static string RemainingSuffix(TimeSpan? remaining) =>
        remaining is { } left ? $" · quedan unos {FormatRemaining(left)}" : string.Empty;

    /// <summary>«3 min», «1 h 5 min» o «2 h».</summary>
    public static string FormatRemaining(TimeSpan remaining)
    {
        int minutes = Math.Max(1, (int)Math.Round(remaining.TotalMinutes, MidpointRounding.AwayFromZero));
        if (minutes < 60)
            return $"{minutes} min";
        int hours = minutes / 60;
        int rest = minutes % 60;
        return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }
}
