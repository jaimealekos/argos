using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Formato de una fuente de audio PCM.</summary>
public sealed record WaveFormatInfo(int SampleRate, int Channels, int BitsPerSample);

/// <summary>No hay ningún dispositivo de captura disponible.</summary>
public sealed class AudioDeviceException : Exception
{
    /// <summary>Crea la excepción con el mensaje de usuario.</summary>
    public AudioDeviceException()
        : base("No hay micrófono disponible. Conecta uno y vuelve a intentarlo.")
    {
    }
}

/// <summary>Abstracción de captura de audio, para poder probar sin micrófono.</summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Formato del PCM que entrega la fuente.</summary>
    WaveFormatInfo Format { get; }

    /// <summary>Se dispara con cada bloque de PCM capturado.</summary>
    event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

    /// <summary>Empieza a capturar.</summary>
    void Start();

    /// <summary>Detiene la captura.</summary>
    void Stop();
}

/// <summary>Fuente que puede avisar de que la captura se ha cortado por un error.</summary>
public interface IAudioSourceFailure
{
    /// <summary>Se dispara si el dispositivo deja de capturar por un error.</summary>
    event EventHandler<Exception>? RecordingStopped;
}

/// <summary>Fuentes de audio del sistema.</summary>
public static class AudioSources
{
    private const int BufferMilliseconds = 100;

    private static readonly WaveFormatInfo MicrophoneFormat = new(44100, 1, 16);

    /// <summary>Micrófono por defecto: 44100 Hz, mono, 16 bits.</summary>
    public static IAudioSource DefaultMicrophone()
    {
        if (!HasMicrophone())
            throw new AudioDeviceException();
        return new WaveInAudioSource(MicrophoneFormat);
    }

    /// <summary>Indica si el equipo tiene algún dispositivo de captura.</summary>
    public static bool HasMicrophone() => WaveInEvent.DeviceCount > 0;

    private sealed class WaveInAudioSource : IAudioSource, IAudioSourceFailure
    {
        private readonly WaveInEvent _waveIn;
        private bool _started;

        public WaveInAudioSource(WaveFormatInfo format)
        {
            Format = format;
            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels),
                BufferMilliseconds = BufferMilliseconds,
            };
            _waveIn.DataAvailable += OnDataAvailable;
            _waveIn.RecordingStopped += OnRecordingStopped;
        }

        public WaveFormatInfo Format { get; }

        public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

        public event EventHandler<Exception>? RecordingStopped;

        public void Start()
        {
            _started = true;
            _waveIn.StartRecording();
        }

        public void Stop()
        {
            if (!_started)
                return;
            _started = false;
            _waveIn.StopRecording();
        }

        public void Dispose()
        {
            _waveIn.DataAvailable -= OnDataAvailable;
            _waveIn.RecordingStopped -= OnRecordingStopped;
            _waveIn.Dispose();
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded <= 0)
                return;
            DataAvailable?.Invoke(this, new ReadOnlyMemory<byte>(e.Buffer, 0, e.BytesRecorded));
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (e.Exception is not null)
                RecordingStopped?.Invoke(this, e.Exception);
        }
    }
}
