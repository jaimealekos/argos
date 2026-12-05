using System;

namespace Argos.App.Memory;

/// <summary>Forma de seguir la sesión en el monitor de la entrevista (tarea 163, módulo 3).</summary>
public enum MonitorFollowMode
{
    /// <summary>Toda la sesión visible; el zoom se aleja solo por escalones.</summary>
    WholeSession,

    /// <summary>La ventana sigue el final de lo grabado.</summary>
    Live,

    /// <summary>El usuario se ha ido atrás a mirar y la ventana no sigue sola.</summary>
    Manual,
}

/// <summary>
/// Ventana de tiempo visible del monitor: qué tramo de la sesión se dibuja y con cuánto zoom.
/// Lógica pura, sin WPF, para poder probar el criterio de aceptación sin interfaz.
/// </summary>
public sealed class InterviewMonitorViewport
{
    private static readonly long[] StepsMs =
    {
        10_000,      // 10 s
        20_000,      // 20 s
        30_000,      // 30 s
        60_000,      // 1 min
        120_000,     // 2 min
        300_000,     // 5 min
        600_000,     // 10 min
        900_000,     // 15 min
        1_200_000,   // 20 min
        1_800_000,   // 30 min
        3_600_000,   // 1 h
        7_200_000,   // 2 h
        14_400_000,  // 4 h
        28_800_000,  // 8 h
        43_200_000,  // 12 h
    };

    /// <summary>Escalones de zoom; el zoom automático salta de uno a otro (nunca es continuo).</summary>
    public static readonly IReadOnlyList<long> SpanStepsMs = Array.AsReadOnly(StepsMs);

    /// <summary>Zoom máximo: 5 s en todo el ancho.</summary>
    public const long MinSpanMs = 5_000;

    /// <summary>En <see cref="MonitorFollowMode.WholeSession"/>, 10 % libre a la derecha.</summary>
    public const double LiveHeadroom = 0.1;

    /// <summary>Modo de seguimiento actual.</summary>
    public MonitorFollowMode Mode { get; private set; } = MonitorFollowMode.WholeSession;

    /// <summary>Instante, en milisegundos, del borde izquierdo visible.</summary>
    public long StartMs { get; private set; }

    /// <summary>Ancho de la ventana visible, en milisegundos.</summary>
    public long SpanMs { get; private set; } = StepsMs[0];

    /// <summary>Instante del borde derecho visible.</summary>
    public long EndMs => StartMs + SpanMs;

    /// <summary>Recalcula la ventana con la duración grabada; se llama en cada fotograma.</summary>
    public void Update(long durationMs)
    {
        long duration = Math.Max(0, durationMs);

        switch (Mode)
        {
            case MonitorFollowMode.WholeSession:
                StartMs = 0;
                SpanMs = WholeSessionSpan(duration);
                break;

            case MonitorFollowMode.Live:
                if (UsableSpan(SpanMs) >= duration)
                {
                    Mode = MonitorFollowMode.WholeSession;
                    StartMs = 0;
                    SpanMs = WholeSessionSpan(duration);
                }
                else
                {
                    StartMs = Math.Max(0,
                        duration - UsableSpan(SpanMs));
                }
                break;

            case MonitorFollowMode.Manual:
                long maxStart = Math.Max(0, duration - SpanMs / 2);
                StartMs = Math.Clamp(StartMs, 0, maxStart);
                break;
        }
    }

    /// <summary>
    /// Acerca (<paramref name="factor"/> &lt; 1) o aleja manteniendo bajo el ancla el mismo instante.
    /// <paramref name="anchorFraction"/> es 0 en el borde izquierdo y 1 en el derecho.
    /// </summary>
    public void ZoomAt(double factor, double anchorFraction, long durationMs)
    {
        long duration = Math.Max(0, durationMs);
        long maxSpan = WholeSessionSpan(duration);
        long newSpan = (long)Math.Round(SpanMs * factor, MidpointRounding.AwayFromZero);
        newSpan = Math.Clamp(newSpan, MinSpanMs, maxSpan);

        double anchor = Math.Clamp(anchorFraction, 0, 1);
        double anchorMs = StartMs + anchor * SpanMs;
        long newStart = Math.Max(0,
            (long)Math.Round(anchorMs - anchor * newSpan));

        if (newSpan == maxSpan)
        {
            Mode = MonitorFollowMode.WholeSession;
            StartMs = 0;
            SpanMs = newSpan;
            return;
        }

        StartMs = newStart;
        SpanMs = newSpan;
        Mode = EndMs >= duration ? MonitorFollowMode.Live : MonitorFollowMode.Manual;
    }

    /// <summary>Desplaza la ventana; llega al máximo solo cuando alcanza el directo.</summary>
    public void Pan(long deltaMs, long durationMs)
    {
        long duration = Math.Max(0, durationMs);
        long liveMax = Math.Max(0,
            duration - UsableSpan(SpanMs));

        if (Mode == MonitorFollowMode.WholeSession && liveMax == 0)
            return;

        StartMs = Math.Clamp(StartMs + deltaMs, 0, liveMax);
        Mode = StartMs == liveMax ? MonitorFollowMode.Live : MonitorFollowMode.Manual;
    }

    /// <summary>Vuelve al zoom automático de toda la sesión.</summary>
    public void ShowWholeSession(long durationMs)
    {
        Mode = MonitorFollowMode.WholeSession;
        Update(durationMs);
    }

    /// <summary>Vuelve a seguir el directo conservando el ancho actual.</summary>
    public void GoLive(long durationMs)
    {
        Mode = MonitorFollowMode.Live;
        Update(durationMs);
    }

    private static long WholeSessionSpan(long durationMs)
    {
        foreach (long step in StepsMs)
        {
            if (UsableSpan(step) >= durationMs)
                return step;
        }

        long span = StepsMs[StepsMs.Length - 1];
        while (UsableSpan(span) < durationMs)
            span *= 2;
        return span;
    }

    /// <summary>
    /// Parte de la ventana que puede ocupar lo grabado: <c>1 - LiveHeadroom</c> (9/10), en enteros
    /// para que los umbrales exactos no dependan de la coma flotante.
    /// </summary>
    private static long UsableSpan(long spanMs) => spanMs * 9 / 10;
}
