namespace Argos.App.Audio;

/// <summary>Estado vivo de la cola de transcripción para una nota.</summary>
public enum TranscriptionLiveState
{
    /// <summary>Está en la cola, pero todavía no se está transcribiendo.</summary>
    Queued,

    /// <summary>Se está transcribiendo ahora mismo.</summary>
    Running,
}

/// <summary>
/// Lo que la cola de transcripción aporta al reproductor: si una nota está en curso o en cola, su
/// porcentaje y el reintento. El estado guardado y los segmentos se leen de la base; esta interfaz
/// solo cubre lo que aún no existe en la colección. La conecta la sesión principal.
/// </summary>
public interface ITranscriptionStatus
{
    /// <summary>Avisa de que cambió el estado vivo de la cola.</summary>
    event EventHandler? Changed;

    /// <summary>Estado vivo de una nota, o null si no está en la cola.</summary>
    TranscriptionLiveState? LiveStateOf(long recordingId);

    /// <summary>Porcentaje de la nota que se está transcribiendo, o null.</summary>
    int? PercentOf(long recordingId);

    /// <summary>Vuelve a poner una nota fallida en la cola.</summary>
    void Retry(long recordingId);
}
