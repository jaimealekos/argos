using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.Core.Audio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Audio;

/// <summary>
/// Reproductor único de la aplicación: nunca suenan dos notas a la vez. La vista previa, el visor,
/// el panel de datos y la pantalla de notas comparten esta instancia de <see cref="AppServices"/>.
/// </summary>
public sealed partial class AudioPlayback : ObservableObject, IDisposable
{
    /// <summary>Al escuchar más de esta fracción se marca la nota como escuchada.</summary>
    public const double ListenedThreshold = 0.8;

    /// <summary>Duración del fundido al parar.</summary>
    public static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(150);

    private const double FadeStepMs = 15;

    /// <summary>Velocidades que rota el botón: 1×, 1,25×, 1,5× y 2×.</summary>
    public static readonly IReadOnlyList<double> Speeds = new[] { 1d, 1.25d, 1.5d, 2d };

    private readonly AppServices _services;
    private IAudioPlaybackBackend? _backend;
    private readonly DispatcherTimer? _positionTimer;
    private readonly DispatcherTimer? _fadeTimer;
    private bool _fading;
    private bool _disposed;
    private long? _listenedRecordingId;
    private bool _retriedCurrent;

    /// <summary>Crea el reproductor con la salida real de la aplicación.</summary>
    public AudioPlayback(AppServices services)
        : this(services, null)
    {
    }

    /// <summary>Crea el reproductor con una salida concreta (pruebas).</summary>
    public AudioPlayback(AppServices services, IAudioPlaybackBackend? backend)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _backend = backend;
        if (_backend is not null)
        {
            _backend.Ended += OnBackendEnded;
            if (_backend is IAudioPlaybackFailureSource failure)
                failure.Failed += OnBackendFailed;
        }

        if (System.Windows.Application.Current is not null)
        {
            _positionTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromSeconds(1d / 30d),
            };
            _positionTimer.Tick += (_, _) => RefreshPosition();

            _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FadeStepMs) };
            _fadeTimer.Tick += (_, _) => FadeStep();
        }
    }

    /// <summary>Salida real creada en el hilo que la usa por primera vez; en pruebas se inyecta.</summary>
    private IAudioPlaybackBackend Backend
    {
        get
        {
            if (_backend is null)
            {
                _backend = new MediaPlayerBackend();
                _backend.Ended += OnBackendEnded;
                if (_backend is IAudioPlaybackFailureSource source)
                    source.Failed += OnBackendFailed;
            }

            return _backend;
        }
    }

    /// <summary>Nota cargada, o null.</summary>
    [ObservableProperty]
    private AudioNote? current;

    /// <summary>Se está reproduciendo.</summary>
    [ObservableProperty]
    private bool isPlaying;

    /// <summary>Posición actual.</summary>
    [ObservableProperty]
    private TimeSpan position;

    /// <summary>Duración de la nota cargada.</summary>
    [ObservableProperty]
    private TimeSpan duration;

    /// <summary>Velocidad actual (1, 1,25, 1,5 o 2).</summary>
    [ObservableProperty]
    private double speed = 1;

    /// <summary>Notas que se reproducen al acabar la actual.</summary>
    public IReadOnlyList<AudioNote> Queue { get; set; } = Array.Empty<AudioNote>();

    /// <summary>Se dispara cuando termina una nota de forma natural.</summary>
    public event EventHandler? Ended;

    /// <summary>Abre una nota; si <paramref name="play"/> es false la deja preparada en pausa.</summary>
    public void Open(AudioNote note, bool play)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (_disposed)
            return;

        StopImmediately();
        _listenedRecordingId = null;
        _retriedCurrent = false;
        Current = note;
        Position = TimeSpan.Zero;
        Duration = TimeSpan.FromMilliseconds(note.Recording.DurationMs);
        Backend.SpeedRatio = Speed;
        Backend.Volume = 1;
        Backend.Open(note.AbsolutePath, play);
        IsPlaying = play;
        if (play)
            _positionTimer?.Start();
        else
            _positionTimer?.Stop();
    }

    /// <summary>Reanuda la nota cargada.</summary>
    public void Play()
    {
        if (Current is null || _disposed)
            return;

        if (Duration > TimeSpan.Zero && Position >= Duration - TimeSpan.FromMilliseconds(20))
            Seek(TimeSpan.Zero);

        Backend.Play();
        IsPlaying = true;
        _positionTimer?.Start();
    }

    /// <summary>Pausa sin perder la posición.</summary>
    public void Pause()
    {
        if (Current is null || _disposed)
            return;

        Backend.Pause();
        IsPlaying = false;
        _positionTimer?.Stop();
    }

    /// <summary>Reproduce o pausa según el estado actual.</summary>
    public void Toggle()
    {
        if (IsPlaying)
            Pause();
        else
            Play();
    }

    /// <summary>Salta a una posición dentro de la nota.</summary>
    public void Seek(TimeSpan target)
    {
        if (Current is null)
            return;

        TimeSpan limit = Duration > TimeSpan.Zero ? Duration : TimeSpan.FromMilliseconds(Current.Recording.DurationMs);
        TimeSpan value = target < TimeSpan.Zero ? TimeSpan.Zero : target > limit ? limit : target;
        Backend.Seek(value);
        Position = value;
        CheckListened();
    }

    /// <summary>Avanza o retrocede la posición.</summary>
    public void SkipBy(TimeSpan delta) => Seek(Position + delta);

    /// <summary>Para con un fundido de <see cref="FadeOut"/>.</summary>
    public void Stop()
    {
        if (Current is null)
            return;

        if (!IsPlaying || _fadeTimer is null)
        {
            StopImmediately();
            return;
        }

        _fading = true;
        _fadeTimer.Start();
    }

    /// <summary>Quita la nota cargada sin fundido; se usa cuando la foto ya no tiene notas.</summary>
    public void Clear() => StopImmediately();

    /// <summary>Rota la velocidad: 1× → 1,25× → 1,5× → 2× → 1×.</summary>
    public void CycleSpeed()
    {
        int index = Speeds.ToList().IndexOf(Speed);
        Speed = Speeds[(index + 1 + Speeds.Count) % Speeds.Count];
        Backend.SpeedRatio = Speed;
    }

    /// <summary>Reproduce la siguiente nota de la cola, si la hay.</summary>
    public void PlayNextInQueue()
    {
        if (Queue.Count == 0)
            return;

        AudioNote next = Queue[0];
        Queue = Queue.Skip(1).ToArray();
        Open(next, play: true);
    }

    private void CheckListened()
    {
        AudioNote? note = Current;
        if (note is null)
            return;

        TimeSpan total = Duration > TimeSpan.Zero ? Duration : TimeSpan.FromMilliseconds(note.Recording.DurationMs);
        if (total <= TimeSpan.Zero || note.Recording.ListenedUtc is not null)
            return;
        if (Position.TotalMilliseconds < total.TotalMilliseconds * ListenedThreshold)
            return;

        MarkListened(note);
    }

    /// <summary>
    /// Marca la nota una sola vez, nunca en solo lectura y fuera del hilo de interfaz: el aviso de
    /// posición llega treinta veces por segundo y no puede escribir la base en ese hilo.
    /// </summary>
    private void MarkListened(AudioNote note)
    {
        // Un audio sin fila (Id 0) no se puede marcar: no existe la nota en el catálogo.
        if (note.Recording.Id <= 0 || _services.Session is { ReadOnly: true }
            || _listenedRecordingId == note.Recording.Id)
        {
            return;
        }

        _listenedRecordingId = note.Recording.Id;
        long recordingId = note.Recording.Id;
        Task task = Task.Run(() => _services.AudioNotes?.MarkListened(recordingId));
        BackgroundTask.Run(task, _services, "No puedo marcar la nota como escuchada",
            "La nota suena, pero no se ha podido recordar como escuchada");
    }

    private void OnBackendFailed(object? sender, Exception error)
    {
        bool wantedPlay = IsPlaying;
        IsPlaying = false;
        _positionTimer?.Stop();
        Trace.TraceWarning($"No se pudo reproducir «{Current?.AbsolutePath}»: {error.Message} (0x{error.HResult:X8})");
        // En una unidad de red, Media Foundation puede dar «no se encuentra» con el fichero presente
        // (visto en la unidad de red E:, 2026-12-03): se reintenta una vez antes de avisar.
        if (Current is { } existing && !_retriedCurrent && File.Exists(existing.AbsolutePath))
        {
            _retriedCurrent = true;
            Backend.Open(existing.AbsolutePath, wantedPlay);
            IsPlaying = wantedPlay;
            if (wantedPlay)
                _positionTimer?.Start();
            return;
        }

        // Una nota sin fichero no es un fallo que merezca un diálogo: un aviso dentro de la ventana
        // (tareas 122 y 130). El diálogo queda para un formato que no se puede leer.
        if (Current is { } note && !File.Exists(note.AbsolutePath))
        {
            _services.Dialogs.Toast("Esta nota no tiene audio: el fichero falta o se ha movido.");
            return;
        }

        _services.Dialogs.ShowError("No puedo reproducir esta nota",
            $"{error.Message} Comprueba que el archivo de audio existe y que su formato es compatible.");
    }

    private void OnBackendEnded(object? sender, EventArgs e)
    {
        IsPlaying = false;
        _positionTimer?.Stop();
        if (Current is { } note)
        {
            Position = Duration > TimeSpan.Zero ? Duration : TimeSpan.FromMilliseconds(note.Recording.DurationMs);
            MarkListened(note);
        }

        Ended?.Invoke(this, EventArgs.Empty);
        PlayNextInQueue();
    }

    private void RefreshPosition()
    {
        if (Current is null)
            return;

        Position = Backend.Position;
        if (Backend.Duration > TimeSpan.Zero)
            Duration = Backend.Duration;
        CheckListened();
        if (!Backend.IsPlaying && IsPlaying)
            IsPlaying = false;
    }

    private void FadeStep()
    {
        if (!_fading)
            return;

        double next = Backend.Volume - (FadeStepMs / FadeOut.TotalMilliseconds);
        if (next <= 0)
        {
            StopImmediately();
            return;
        }

        Backend.Volume = next;
    }

    private void StopImmediately()
    {
        _fading = false;
        _fadeTimer?.Stop();
        _positionTimer?.Stop();
        Backend.Volume = 1;
        Backend.Stop();
        IsPlaying = false;
        Position = TimeSpan.Zero;
        Duration = TimeSpan.Zero;
        Current = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _positionTimer?.Stop();
        _fadeTimer?.Stop();
        _backend?.Ended -= OnBackendEnded;
        if (_backend is IAudioPlaybackFailureSource failure)
            failure.Failed -= OnBackendFailed;
        _backend?.Dispose();
    }
}
