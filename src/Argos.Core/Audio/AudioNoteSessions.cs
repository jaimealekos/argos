using Argos.Core.Model;

namespace Argos.Core.Audio;

/// <summary>
/// Deduce las sesiones de entrevista de las notas que no tienen `session_id`: misma sesión si
/// entre el final de una nota y el comienzo de la siguiente pasa menos de un hueco.
/// </summary>
public static class AudioNoteSessions
{
    /// <summary>Hueco máximo entre notas de una misma sesión: diez minutos.</summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Asigna a cada grabación su sesión. Las que traen `session_id` lo conservan; las demás se
    /// agrupan por huecos y toman como id el `created_utc` de la primera de su sesión.
    /// </summary>
    public static IReadOnlyDictionary<long, long> Derive(IReadOnlyList<Recording> ordered, TimeSpan gap)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        if (gap <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(gap), "El hueco entre sesiones debe ser positivo.");

        var sessions = new Dictionary<long, long>(ordered.Count);
        long? currentSession = null;
        long? lastEndMs = null;
        foreach (Recording recording in ordered)
        {
            long startMs = recording.CreatedUtc * 1000;
            long endMs = startMs + recording.DurationMs;

            if (recording.SessionId is long explicitSession)
            {
                currentSession = explicitSession;
            }
            else if (currentSession is null || lastEndMs is null || startMs - lastEndMs.Value >= gap.TotalMilliseconds)
            {
                currentSession = recording.CreatedUtc;
            }

            sessions[recording.Id] = currentSession.Value;
            lastEndMs = endMs;
        }

        return sessions;
    }
}
