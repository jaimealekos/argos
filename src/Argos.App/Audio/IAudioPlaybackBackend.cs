namespace Argos.App.Audio;

/// <summary>
/// Salida de audio del reproductor. En la aplicación la implementa <see cref="MediaPlayerBackend"/>;
/// las pruebas usan una falsa para no depender de Media Foundation ni de altavoces.
/// </summary>
public interface IAudioPlaybackBackend : IDisposable
{
    /// <summary>El audio llegó al final.</summary>
    event EventHandler? Ended;

    /// <summary>Se está reproduciendo.</summary>
    bool IsPlaying { get; }

    /// <summary>Posición actual.</summary>
    TimeSpan Position { get; }

    /// <summary>Duración del audio cargado; cero si no se conoce.</summary>
    TimeSpan Duration { get; }

    /// <summary>Velocidad de reproducción (1×, 1,25×, 1,5×, 2×).</summary>
    double SpeedRatio { get; set; }

    /// <summary>Volumen de 0 a 1; lo usa el fundido al parar.</summary>
    double Volume { get; set; }

    /// <summary>Carga un fichero y, si se pide, empieza a sonar.</summary>
    void Open(string path, bool play);

    /// <summary>Reanuda la reproducción.</summary>
    void Play();

    /// <summary>Pausa sin perder la posición.</summary>
    void Pause();

    /// <summary>Detiene y libera el fichero cargado.</summary>
    void Stop();

    /// <summary>Salta a una posición.</summary>
    void Seek(TimeSpan position);
}

/// <summary>Salida que puede avisar de un fallo al cargar o reproducir; opcional para las pruebas.</summary>
public interface IAudioPlaybackFailureSource
{
    /// <summary>La salida no pudo cargar o reproducir el audio.</summary>
    event EventHandler<Exception>? Failed;
}
