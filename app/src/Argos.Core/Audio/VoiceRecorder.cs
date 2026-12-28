using System.IO;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Graba la señal PCM de una fuente de audio en un WAV temporal.</summary>
public sealed class VoiceRecorder : IDisposable
{
    private const int LevelWindowMilliseconds = 100;

    private readonly IAudioSource _source;
    private readonly object _lock = new();
    private readonly Queue<short> _recentSamples = new();

    private WaveFileWriter? _writer;
    private TimeSpan _lastDuration;
    private int _windowSampleCount = 1;
    private bool _disposed;

    /// <summary>Crea un grabador sobre la fuente de audio indicada.</summary>
    public VoiceRecorder(IAudioSource source)
        => _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>Falla la captura (micrófono desconectado, disco lleno).</summary>
    public event EventHandler<Exception>? RecordingFailed;

    /// <summary>
    /// Onda en vivo de la grabación en curso, creada al empezar si la fuente entrega 16 bits.
    /// Al parar se conserva la última sesión hasta el siguiente <see cref="Start"/>.
    /// </summary>
    public LiveWaveform? Live { get; private set; }

    /// <summary>Hay una grabación en curso.</summary>
    public bool IsRecording
    {
        get
        {
            lock (_lock)
                return _writer is not null;
        }
    }

    /// <summary>Duración de audio grabada (la última si ya se paró).</summary>
    public TimeSpan Elapsed
    {
        get
        {
            lock (_lock)
                return _writer?.TotalTime ?? _lastDuration;
        }
    }

    /// <summary>Pico de los últimos 100 ms, de 0 a 1, para el vúmetro.</summary>
    public float Level
    {
        get
        {
            lock (_lock)
            {
                if (_recentSamples.Count == 0)
                    return 0f;

                short peak = 0;
                foreach (short sample in _recentSamples)
                {
                    short absolute = sample == short.MinValue ? short.MaxValue : Math.Abs(sample);
                    if (absolute > peak)
                        peak = absolute;
                }
                return peak / 32768f;
            }
        }
    }

    /// <summary>RMS de los últimos 100 ms, de 0 a 1, para el medidor logarítmico.</summary>
    public float RmsLevel
    {
        get
        {
            lock (_lock)
            {
                if (_recentSamples.Count == 0)
                    return 0f;

                double sum = 0;
                foreach (short sample in _recentSamples)
                {
                    double value = sample / 32768d;
                    sum += value * value;
                }
                return (float)Math.Sqrt(sum / _recentSamples.Count);
            }
        }
    }

    /// <summary>Bytes de audio escritos hasta ahora.</summary>
    public long BytesWritten
    {
        get
        {
            lock (_lock)
                return _writer?.Length ?? 0;
        }
    }

    /// <summary>Empieza a grabar en el WAV temporal indicado.</summary>
    public void Start(string tempWavPath)
    {
        if (tempWavPath is null)
            throw new ArgumentNullException(nameof(tempWavPath));

        lock (_lock)
        {
            if (_writer is not null)
                throw new InvalidOperationException("Ya hay una grabación en curso.");

            WaveFormatInfo info = _source.Format;
            var format = new WaveFormat(info.SampleRate, info.BitsPerSample, info.Channels);
            _writer = new WaveFileWriter(tempWavPath, format);
            Live = info.BitsPerSample == 16 ? new LiveWaveform(info.SampleRate, info.Channels) : null;
            _recentSamples.Clear();
            _windowSampleCount = Math.Max(1, info.SampleRate * info.Channels * LevelWindowMilliseconds / 1000);
            _lastDuration = TimeSpan.Zero;
        }

        _source.DataAvailable += OnDataAvailable;
        if (_source is IAudioSourceFailure failure)
            failure.RecordingStopped += OnRecordingStopped;
        try
        {
            _source.Start();
        }
        catch
        {
            _source.DataAvailable -= OnDataAvailable;
            if (_source is IAudioSourceFailure failed)
                failed.RecordingStopped -= OnRecordingStopped;
            lock (_lock)
            {
                _writer?.Dispose();
                _writer = null;
                Live = null;
                _recentSamples.Clear();
            }
            throw;
        }
    }

    /// <summary>
    /// Detiene la grabación y cierra el WAV. Cada paso del cierre se intenta aunque otro falle:
    /// primero se cierra el fichero y después se informa del primer error para que quien llama
    /// pueda mantener la grabación a salvo y avisar al usuario.
    /// </summary>
    public TimeSpan Stop()
    {
        lock (_lock)
        {
            if (_writer is null)
                throw new InvalidOperationException("No hay ninguna grabación en curso.");
        }

        _source.DataAvailable -= OnDataAvailable;
        if (_source is IAudioSourceFailure failure)
            failure.RecordingStopped -= OnRecordingStopped;

        Exception? error = null;
        try
        {
            _source.Stop();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex;
        }

        TimeSpan duration;
        lock (_lock)
        {
            WaveFileWriter? writer = _writer;
            duration = _lastDuration;
            if (writer is not null)
            {
                try
                {
                    duration = _lastDuration = writer.TotalTime;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    error ??= ex;
                }

                try
                {
                    writer.Dispose();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    error ??= ex;
                }

                _writer = null;
                _recentSamples.Clear();
            }
        }

        if (error is not null)
            throw new IOException($"No se pudo cerrar el WAV de la entrevista: {error.Message}", error);

        return duration;
    }

    /// <summary>Vuelca a disco el audio y actualiza la cabecera del WAV.</summary>
    public void Flush()
    {
        lock (_lock)
            _writer?.Flush();
    }

    private void OnDataAvailable(object? sender, ReadOnlyMemory<byte> data)
    {
        byte[] buffer = data.ToArray();
        try
        {
            lock (_lock)
            {
                if (_writer is null)
                    return;

                _writer.Write(buffer, 0, buffer.Length);
                Live?.AppendPcm16(buffer);

                if (_source.Format.BitsPerSample != 16)
                    return;

                int samples = buffer.Length / 2;
                for (int i = 0; i < samples; i++)
                    _recentSamples.Enqueue((short)(buffer[i * 2] | (buffer[i * 2 + 1] << 8)));

                while (_recentSamples.Count > _windowSampleCount)
                    _recentSamples.Dequeue();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            RecordingFailed?.Invoke(this, ex);
        }
    }

    private void OnRecordingStopped(object? sender, Exception exception)
    {
        if (exception is not null)
            RecordingFailed?.Invoke(this, exception);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _source.DataAvailable -= OnDataAvailable;
        if (_source is IAudioSourceFailure failure)
            failure.RecordingStopped -= OnRecordingStopped;

        Exception? error = null;
        lock (_lock)
        {
            if (_writer is not null)
            {
                try
                {
                    _source.Stop();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    error = ex;
                }

                try
                {
                    _writer.Dispose();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    error ??= ex;
                }

                _writer = null;
                _recentSamples.Clear();
            }
        }

        try
        {
            _source.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error ??= ex;
        }

        if (error is not null)
            throw new IOException($"No se pudo liberar la captura de la entrevista: {error.Message}", error);
    }
}
