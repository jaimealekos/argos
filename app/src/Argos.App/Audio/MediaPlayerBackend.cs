using System.Windows.Media;

namespace Argos.App.Audio;

/// <summary>
/// Implementación real sobre <see cref="MediaPlayer"/> (Media Foundation: mp3, m4a y wav).
/// Se usa siempre desde el hilo de interfaz.
/// </summary>
public sealed class MediaPlayerBackend : IAudioPlaybackBackend, IAudioPlaybackFailureSource
{
    private readonly MediaPlayer _player = new();
    private TimeSpan _duration;
    private bool _isPlaying;

    /// <summary>Crea la salida y engancha el final de la reproducción.</summary>
    public MediaPlayerBackend()
    {
        _player.MediaEnded += (_, _) =>
        {
            _isPlaying = false;
            Ended?.Invoke(this, EventArgs.Empty);
        };
        _player.MediaFailed += (_, args) =>
        {
            _isPlaying = false;
            Failed?.Invoke(this, args.ErrorException ?? new InvalidOperationException(args.ErrorException?.Message ?? "No se pudo reproducir el audio."));
        };
        _player.MediaOpened += (_, _) =>
        {
            if (_player.NaturalDuration.HasTimeSpan)
                _duration = _player.NaturalDuration.TimeSpan;
        };
    }

    /// <inheritdoc />
    public event EventHandler? Ended;

    /// <inheritdoc />
    public event EventHandler<Exception>? Failed;

    /// <inheritdoc />
    public bool IsPlaying => _isPlaying;

    /// <inheritdoc />
    public TimeSpan Position => _player.Position;

    /// <inheritdoc />
    public TimeSpan Duration => _duration;

    /// <inheritdoc />
    public double SpeedRatio
    {
        get => _player.SpeedRatio;
        set => _player.SpeedRatio = value;
    }

    /// <inheritdoc />
    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
    }

    /// <inheritdoc />
    public void Open(string path, bool play)
    {
        _player.Close();
        _duration = TimeSpan.Zero;
        _player.Open(new Uri(path, UriKind.Absolute));
        if (play)
        {
            _isPlaying = true;
            _player.Play();
        }
    }

    /// <inheritdoc />
    public void Play()
    {
        _isPlaying = true;
        _player.Play();
    }

    /// <inheritdoc />
    public void Pause()
    {
        _isPlaying = false;
        _player.Pause();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _isPlaying = false;
        _player.Close();
    }

    /// <inheritdoc />
    public void Seek(TimeSpan position) => _player.Position = position;

    /// <inheritdoc />
    public void Dispose()
    {
        _isPlaying = false;
        _player.Close();
    }
}
