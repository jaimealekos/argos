namespace Argos.Core.Audio;

/// <summary>
/// Nivel de entrada del micrófono para el ecualizador de la entrevista: escala logarítmica,
/// subida rápida, bajada lenta y aviso de silencio.
/// </summary>
public sealed class InputLevelMeter
{
    /// <summary>Umbral por debajo del cual se considera que no llega sonido.</summary>
    public const double SilenceDb = -50;

    /// <summary>Segundos seguidos de silencio que disparan el aviso.</summary>
    public const int SilenceSeconds = 5;

    /// <summary>Factor de subida del suavizado.</summary>
    public const float Attack = 0.6f;

    /// <summary>Factor de bajada del suavizado.</summary>
    public const float Release = 0.15f;

    private const double FloorDb = -60;

    private TimeSpan? _silentSince;

    /// <summary>Nivel suavizado de 0 a 1.</summary>
    public float Level { get; private set; }

    /// <summary>Lleva <see cref="SilenceSeconds"/> segundos por debajo de <see cref="SilenceDb"/>.</summary>
    public bool IsSilent { get; private set; }

    /// <summary>Actualiza el medidor con el RMS del último búfer de captura.</summary>
    public void Update(double rms, TimeSpan elapsed)
    {
        double db = ToDecibels(rms);
        float target = Normalize(db);
        Level = target > Level
            ? Level + (target - Level) * Attack
            : Level + (target - Level) * Release;
        Level = Math.Clamp(Level, 0f, 1f);

        if (db <= SilenceDb)
        {
            _silentSince ??= elapsed;
            IsSilent = elapsed - _silentSince.Value >= TimeSpan.FromSeconds(SilenceSeconds);
        }
        else
        {
            _silentSince = null;
            IsSilent = false;
        }
    }

    /// <summary>Decibelios de una amplitud lineal (0..1).</summary>
    public static double ToDecibels(double rms) =>
        rms <= 0 ? double.NegativeInfinity : 20 * Math.Log10(rms);

    /// <summary>Pasa decibelios a 0..1 con la escala de -60 dB (silencio) a 0 dB (máximo).</summary>
    public static float Normalize(double decibels)
    {
        if (double.IsNegativeInfinity(decibels))
            return 0f;
        return (float)Math.Clamp((decibels - FloorDb) / -FloorDb, 0d, 1d);
    }
}
