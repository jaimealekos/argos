namespace Argos.Core.Analysis;

/// <summary>Estado de un trabajo de análisis.</summary>
public enum JobState { Idle, Running, Paused, Completed, Cancelled, Failed }

/// <summary>Instantánea del progreso de un análisis.</summary>
/// <param name="Total">Fotos dentro del ámbito.</param>
/// <param name="Done">Fotos procesadas en esta ejecución.</param>
/// <param name="Skipped">Fotos cuya tarea pedida ya estaba hecha.</param>
/// <param name="Failed">Fotos que fallaron sin detener el trabajo.</param>
/// <param name="FacesFound">Caras nuevas creadas en esta ejecución.</param>
/// <param name="Elapsed">Tiempo desde el arranque del trabajo.</param>
/// <param name="Remaining">Estimación restante según la media móvil, o null si aún no hay base.</param>
/// <param name="Current">Ruta relativa de la foto en curso, o un aviso del motor.</param>
public sealed record AnalysisProgress(int Total, int Done, int Skipped, int Failed, int FacesFound,
    TimeSpan Elapsed, TimeSpan? Remaining, string? Current);
