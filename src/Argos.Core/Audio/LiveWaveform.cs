namespace Argos.Core.Audio;

/// <summary>
/// Picos del audio capturado en casillas de 10 ms, con una pirámide de máximos para responder
/// consultas de dibujo de cualquier tramo sin recorrer la sesión entera. Seguro entre hilos: un
/// escritor (el hilo de captura) y varios lectores (el hilo de interfaz).
/// </summary>
public sealed class LiveWaveform
{
    /// <summary>Resolución base: una casilla cada 10 ms.</summary>
    public const int BucketMilliseconds = 10;

    /// <summary>Cada nivel de la pirámide resume esta cantidad de casillas del nivel anterior.</summary>
    public const int LevelFactor = 4;

    /// <summary>Pico a partir del cual una muestra se considera saturada.</summary>
    public const float ClipThreshold = 0.99f;

    private const int MaxLevels = 16;
    private const float Normalizer = 1f / 32768f;

    private readonly object _lock = new();
    private readonly int _channels;
    private readonly double _framesPerBucket;
    private readonly List<float>[] _levels = new List<float>[MaxLevels];
    private readonly int[] _groupCount = new int[MaxLevels];
    private readonly float[] _groupMax = new float[MaxLevels];
    private readonly byte[] _pendingBytes;
    private readonly int _frameBytes;

    private int _pendingCount;
    private long _totalFrames;
    private long _nextBoundary;
    private float _bucketPeak;

    /// <summary>Crea el acumulador para un PCM de <paramref name="sampleRate"/> Hz y los canales dados.</summary>
    public LiveWaveform(int sampleRate, int channels)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "La frecuencia de muestreo debe ser mayor que cero.");
        if (channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels), channels, "El número de canales debe ser mayor que cero.");

        _channels = channels;
        _frameBytes = 2 * channels;
        _framesPerBucket = sampleRate * (double)BucketMilliseconds / 1000.0;
        _pendingBytes = new byte[_frameBytes];
        for (int level = 0; level < _levels.Length; level++)
            _levels[level] = new List<float>();

        _nextBoundary = (long)Math.Ceiling(_framesPerBucket);
    }

    /// <summary>Duración de las casillas completas.</summary>
    public long DurationMs
    {
        get
        {
            lock (_lock)
                return _levels[0].Count * (long)BucketMilliseconds;
        }
    }

    /// <summary>Casillas leídas por la última llamada a <see cref="Fill"/>; lo usan las pruebas de coste.</summary>
    internal long LastBucketReads { get; private set; }

    /// <summary>Acumula un bloque de PCM 16 bits little-endian entrelazado.</summary>
    public void AppendPcm16(ReadOnlySpan<byte> pcm)
    {
        lock (_lock)
        {
            int offset = 0;
            if (_pendingCount > 0)
            {
                while (_pendingCount < _frameBytes && offset < pcm.Length)
                    _pendingBytes[_pendingCount++] = pcm[offset++];

                if (_pendingCount < _frameBytes)
                    return;

                ProcessFrame(new ReadOnlySpan<byte>(_pendingBytes, 0, _frameBytes));
                _pendingCount = 0;
            }

            while (pcm.Length - offset >= _frameBytes)
            {
                ProcessFrame(pcm.Slice(offset, _frameBytes));
                offset += _frameBytes;
            }

            int remaining = pcm.Length - offset;
            for (int index = 0; index < remaining; index++)
                _pendingBytes[index] = pcm[offset + index];
            _pendingCount = remaining;
        }
    }

    /// <summary>Pico del tramo <paramref name="fromMs"/>–<paramref name="toMs"/>, de 0 a 1; 0 si está vacío o fuera.</summary>
    public float PeakAt(long fromMs, long toMs)
    {
        lock (_lock)
            return PeakAtCore(fromMs, toMs);
    }

    /// <summary>Reparte el tramo en <paramref name="peaks"/>.Length columnas y devuelve el pico de cada una.</summary>
    public void Fill(long fromMs, long toMs, Span<float> peaks)
    {
        if (peaks.Length == 0)
            return;

        if (fromMs >= toMs)
        {
            peaks.Clear();
            return;
        }

        lock (_lock)
        {
            LastBucketReads = 0;
            long span = toMs - fromMs;
            for (int column = 0; column < peaks.Length; column++)
            {
                long start = fromMs + (long)column * span / peaks.Length;
                long end = fromMs + (long)(column + 1) * span / peaks.Length;
                peaks[column] = PeakAtCore(start, end);
            }
        }
    }

    /// <summary>Indica si en el tramo hay algún pico saturado.</summary>
    public bool HasClipping(long fromMs, long toMs)
    {
        lock (_lock)
            return PeakAtCore(fromMs, toMs) >= ClipThreshold;
    }

    private void ProcessFrame(ReadOnlySpan<byte> frame)
    {
        int magnitude = 0;
        for (int channel = 0; channel < _channels; channel++)
        {
            int low = frame[channel * 2];
            int high = frame[channel * 2 + 1];
            short sample = (short)(low | (high << 8));
            int current = sample < 0 ? -sample : sample;
            if (current > magnitude)
                magnitude = current;
        }

        float peak = magnitude * Normalizer;
        if (peak > _bucketPeak)
            _bucketPeak = peak;

        _totalFrames++;
        if (_totalFrames < _nextBoundary)
            return;

        AddBucket(_bucketPeak);
        _bucketPeak = 0f;
        _nextBoundary = (long)Math.Ceiling((_levels[0].Count + 1) * _framesPerBucket);
    }

    private void AddBucket(float peak)
    {
        _levels[0].Add(peak);
        float value = peak;
        for (int level = 1; level < _levels.Length; level++)
        {
            if (_groupCount[level] == 0 || value > _groupMax[level])
                _groupMax[level] = value;

            _groupCount[level]++;
            if (_groupCount[level] < LevelFactor)
                return;

            value = _groupMax[level];
            _levels[level].Add(value);
            _groupCount[level] = 0;
            _groupMax[level] = 0f;
        }
    }

    private float PeakAtCore(long fromMs, long toMs)
    {
        long duration = _levels[0].Count * (long)BucketMilliseconds;
        long start = Math.Max(0, fromMs);
        long end = Math.Min(duration, toMs);
        if (start > end)
            return 0f;

        if (start == end)
        {
            if (start >= duration)
                return 0f;

            return _levels[0][(int)(start / BucketMilliseconds)];
        }

        long first = start / BucketMilliseconds;
        long last = (end + BucketMilliseconds - 1) / BucketMilliseconds;
        return MaxRange(first, last);
    }

    private float MaxRange(long start, long end)
    {
        long width = end - start;
        if (width <= 0)
            return 0f;

        int level = 0;
        long factor = 1;
        while (level + 1 < _levels.Length && factor * LevelFactor <= width)
        {
            level++;
            factor *= LevelFactor;
        }

        long alignedFirst = (start + factor - 1) / factor;
        long alignedLast = end / factor;
        if (alignedFirst >= alignedLast)
        {
            if (level == 0)
            {
                float max = 0f;
                for (long index = start; index < end; index++)
                {
                    LastBucketReads++;
                    max = Math.Max(max, _levels[0][(int)index]);
                }
                return max;
            }

            long middle = start + width / 2;
            return Math.Max(MaxRange(start, middle), MaxRange(middle, end));
        }

        float peak = 0f;
        long leftEnd = alignedFirst * factor;
        if (leftEnd > start)
            peak = Math.Max(peak, MaxRange(start, leftEnd));

        peak = Math.Max(peak, MaxAligned(level, alignedFirst, alignedLast));

        long rightStart = alignedLast * factor;
        if (rightStart < end)
            peak = Math.Max(peak, MaxRange(rightStart, end));

        return peak;
    }

    private float MaxAligned(int level, long start, long end)
    {
        if (start >= end)
            return 0f;

        if (level == 0)
        {
            float max = 0f;
            for (long index = start; index < end; index++)
            {
                LastBucketReads++;
                max = Math.Max(max, _levels[0][(int)index]);
            }
            return max;
        }

        float peak = 0f;
        for (long index = start; index < end; index++)
        {
            LastBucketReads++;
            peak = Math.Max(peak, _levels[level][(int)index]);
        }

        return peak;
    }
}
