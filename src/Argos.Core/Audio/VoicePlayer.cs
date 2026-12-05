using System.Diagnostics;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Reproduce una grabación con WaveOutEvent sobre MediaFoundationReader.</summary>
public sealed class VoicePlayer : IDisposable
{
    private readonly WaveOutEvent _output = new();
    private MediaFoundationReader? _reader;
    private bool _disposed;

    /// <summary>Se dispara cuando la reproducción termina sola.</summary>
    public event EventHandler? Finished;

    /// <summary>Se está reproduciendo audio.</summary>
    public bool IsPlaying => _output.PlaybackState == PlaybackState.Playing;

    /// <summary>Posición actual de reproducción; cero si no hay nada cargado.</summary>
    public TimeSpan Position => _reader?.CurrentTime ?? TimeSpan.Zero;

    /// <summary>Duración del audio cargado; cero si no hay nada.</summary>
    public TimeSpan Duration => _reader?.TotalTime ?? TimeSpan.Zero;

    /// <summary>Carga y reproduce el fichero indicado.</summary>
    public void Play(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));

        Stop();
        _reader = new MediaFoundationReader(path);
        _output.Init(_reader);
        _output.PlaybackStopped += OnPlaybackStopped;
        _output.Play();
    }

    /// <summary>Pausa la reproducción en curso.</summary>
    public void Pause()
    {
        if (_output.PlaybackState == PlaybackState.Playing)
            _output.Pause();
    }

    /// <summary>Detiene la reproducción y libera el lector.</summary>
    public void Stop()
    {
        if (_reader is null)
            return;

        _output.PlaybackStopped -= OnPlaybackStopped;
        _output.Stop();
        _reader.Dispose();
        _reader = null;
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
        {
            Finished?.Invoke(this, EventArgs.Empty);
            return;
        }

        Trace.TraceWarning(
            $"Falló la reproducción de la grabación; vuelve a intentarlo. {e.Exception.Message}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        Stop();
        _output.Dispose();
    }
}
