namespace Argos.App.Audio;

/// <summary>
/// Reparto de la onda en barras y conversión entre píxeles y tiempo. Se separa de la vista para
/// poder probar el criterio de aceptación (clic a 3/4 → 3:00 en una nota de 4 min).
/// </summary>
public static class WaveformGeometry
{
    /// <summary>Ancho de una barra y separación entre barras (docs/DISENO.md, notas de audio).</summary>
    public const double BarWidth = 2;

    /// <summary>Separación entre barras.</summary>
    public const double BarGap = 1;

    /// <summary>Número de barras que caben en un ancho.</summary>
    public static int BarCount(double width) =>
        width <= 0 ? 0 : Math.Max(0, (int)Math.Floor((width + BarGap) / (BarWidth + BarGap)));

    /// <summary>Posición temporal de un punto horizontal del control.</summary>
    public static TimeSpan PositionFromX(double x, double width, TimeSpan duration)
    {
        if (width <= 0 || duration <= TimeSpan.Zero)
            return TimeSpan.Zero;

        double fraction = Math.Clamp(x / width, 0, 1);
        return TimeSpan.FromTicks((long)Math.Round(duration.Ticks * fraction));
    }

    /// <summary>Posición horizontal de un instante, de 0 al ancho del control.</summary>
    public static double XFromPosition(TimeSpan position, TimeSpan duration, double width)
    {
        if (duration <= TimeSpan.Zero || width <= 0)
            return 0;

        double fraction = Math.Clamp(position.Ticks / (double)duration.Ticks, 0, 1);
        return width * fraction;
    }

    /// <summary>Índice de la barra que contiene un punto, o −1 fuera.</summary>
    public static int BarAt(double x, double width)
    {
        int count = BarCount(width);
        if (count == 0)
            return -1;

        int index = (int)Math.Floor(x / (BarWidth + BarGap));
        return index >= 0 && index < count ? index : -1;
    }
}
