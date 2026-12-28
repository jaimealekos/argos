using System.Diagnostics;
using System.IO;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>
/// Picos mínimo y máximo de una nota para pintar su forma de onda. Se guardan cien pares por
/// segundo en `_argos\audio\ondas`, con el tamaño y la fecha del audio para invalidarlos.
/// </summary>
public sealed class WaveformPeaks
{
    /// <summary>Un par mínimo/máximo cada 10 ms.</summary>
    public const int PeaksPerSecond = 100;

    private const int CacheVersion = 2;
    private const int MaxCachedPeaks = 10_000_000;
    private const int SampleBufferSize = 16 * 1024;

    private WaveformPeaks(TimeSpan duration, ReadOnlyMemory<sbyte> min, ReadOnlyMemory<sbyte> max)
    {
        Duration = duration;
        Min = min;
        Max = max;
    }

    /// <summary>Duración del audio.</summary>
    public TimeSpan Duration { get; }

    /// <summary>Mínimo de cada tramo de 10 ms, de −127 a 127 y normalizado al pico del fichero.</summary>
    public ReadOnlyMemory<sbyte> Min { get; }

    /// <summary>Máximo de cada tramo de 10 ms, de −127 a 127 y normalizado al pico del fichero.</summary>
    public ReadOnlyMemory<sbyte> Max { get; }

    /// <summary>Calcula los picos mezclando el audio a mono y recorriéndolo por tramos.</summary>
    public static WaveformPeaks Compute(string audioPath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(audioPath);
        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException(
                $"No se encuentra el audio «{Path.GetFileName(audioPath)}»; puede que se haya movido o borrado.", audioPath);
        }

        MediaFoundationApi.Startup();
        using var reader = new MediaFoundationReader(audioPath);
        int channels = Math.Max(1, reader.WaveFormat.Channels);
        int sampleRate = Math.Max(1, reader.WaveFormat.SampleRate);
        double bucketSize = sampleRate / (double)PeaksPerSecond;

        var mins = new List<float>();
        var maxs = new List<float>();
        float bucketMin = 0;
        float bucketMax = 0;
        long monoIndex = 0;
        int currentBucket = 0;

        ISampleProvider samples = reader.ToSampleProvider();
        float[] buffer = new float[SampleBufferSize * channels];
        int read;
        while ((read = samples.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            int frames = read / channels;
            for (int frame = 0; frame < frames; frame++)
            {
                float value = 0;
                for (int channel = 0; channel < channels; channel++)
                    value += buffer[frame * channels + channel];
                value /= channels;

                int bucket = (int)(monoIndex / bucketSize);
                while (bucket > currentBucket)
                {
                    mins.Add(bucketMin);
                    maxs.Add(bucketMax);
                    bucketMin = 0;
                    bucketMax = 0;
                    currentBucket++;
                }

                if (value < bucketMin)
                    bucketMin = value;
                if (value > bucketMax)
                    bucketMax = value;
                monoIndex++;
            }
        }

        if (monoIndex > 0)
        {
            mins.Add(bucketMin);
            maxs.Add(bucketMax);
        }

        float peak = 0;
        foreach (float value in mins)
            peak = Math.Max(peak, Math.Abs(value));
        foreach (float value in maxs)
            peak = Math.Max(peak, Math.Abs(value));

        var min = new sbyte[mins.Count];
        var max = new sbyte[maxs.Count];
        for (int index = 0; index < mins.Count; index++)
        {
            min[index] = Normalize(mins[index], peak);
            max[index] = Normalize(maxs[index], peak);
        }

        TimeSpan duration = reader.TotalTime > TimeSpan.Zero
            ? reader.TotalTime
            : TimeSpan.FromSeconds(min.Length / (double)PeaksPerSecond);
        return new WaveformPeaks(duration, min, max);
    }

    /// <summary>Picos guardados del audio, o null si no hay caché o está caducada.</summary>
    public static WaveformPeaks? TryLoadCached(string audioDir, string audioPath)
    {
        ArgumentNullException.ThrowIfNull(audioDir);
        ArgumentNullException.ThrowIfNull(audioPath);

        string cachePath = CachePath(audioDir, audioPath);
        if (!File.Exists(cachePath))
            return null;

        var audio = new FileInfo(audioPath);
        if (!audio.Exists)
            return null;

        try
        {
            using var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream);
            if (reader.ReadByte() != 'A' || reader.ReadByte() != 'R' || reader.ReadByte() != 'G' || reader.ReadByte() != 'P')
                return null;
            if (reader.ReadInt32() != CacheVersion)
                return null;
            if (reader.ReadInt64() != audio.Length || reader.ReadInt64() != audio.LastWriteTimeUtc.Ticks)
                return null;

            long durationTicks = reader.ReadInt64();
            if (durationTicks < 0)
                return null;

            int count = reader.ReadInt32();
            if (count < 0 || count > MaxCachedPeaks)
                return null;

            var min = new sbyte[count];
            var max = new sbyte[count];
            for (int index = 0; index < count; index++)
                min[index] = reader.ReadSByte();
            for (int index = 0; index < count; index++)
                max[index] = reader.ReadSByte();

            return new WaveformPeaks(TimeSpan.FromTicks(durationTicks), min, max);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo leer la caché de la onda «{cachePath}»: {ex.Message}");
            return null;
        }
    }

    /// <summary>Devuelve la caché si vale y, si no, calcula la onda y la guarda.</summary>
    public static WaveformPeaks GetOrCompute(string audioDir, string audioPath, CancellationToken ct)
    {
        WaveformPeaks? cached = TryLoadCached(audioDir, audioPath);
        if (cached is not null)
            return cached;

        WaveformPeaks peaks = Compute(audioPath, ct);
        peaks.Save(audioDir, audioPath);
        return peaks;
    }

    /// <summary>Mínimo y máximo del tramo <paramref name="index"/> al dividir la onda en tantos tramos.</summary>
    public (float Min, float Max) Bucket(int index, int bucketCount)
    {
        if (bucketCount < 1 || index < 0 || index >= bucketCount)
            throw new ArgumentOutOfRangeException(nameof(bucketCount), "El tramo pedido se sale de la onda.");

        int count = Min.Length;
        if (count == 0)
            return (0, 0);

        int start = (int)((long)index * count / bucketCount);
        int end = (int)((long)(index + 1) * count / bucketCount);
        if (end <= start)
            end = Math.Min(count, start + 1);

        sbyte min = sbyte.MaxValue;
        sbyte max = sbyte.MinValue;
        ReadOnlySpan<sbyte> minSpan = Min.Span;
        ReadOnlySpan<sbyte> maxSpan = Max.Span;
        for (int peak = start; peak < end; peak++)
        {
            if (minSpan[peak] < min)
                min = minSpan[peak];
            if (maxSpan[peak] > max)
                max = maxSpan[peak];
        }

        return (min / 127f, max / 127f);
    }

    private void Save(string audioDir, string audioPath)
    {
        string cachePath = CachePath(audioDir, audioPath);
        string temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string directory = Path.GetDirectoryName(cachePath)!;
            Directory.CreateDirectory(directory);
            var audio = new FileInfo(audioPath);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((byte)'A');
                writer.Write((byte)'R');
                writer.Write((byte)'G');
                writer.Write((byte)'P');
                writer.Write(CacheVersion);
                writer.Write(audio.Length);
                writer.Write(audio.LastWriteTimeUtc.Ticks);
                writer.Write(Duration.Ticks);
                writer.Write(Min.Length);
                foreach (sbyte value in Min.Span)
                    writer.Write(value);
                foreach (sbyte value in Max.Span)
                    writer.Write(value);
            }
            File.Move(temp, cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo guardar la caché de la onda «{cachePath}»: {ex.Message}");
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo borrar el temporal «{path}»: {ex.Message}");
        }
    }

    private static string CachePath(string audioDir, string audioPath)
        => Path.Combine(audioDir, "ondas", Path.GetFileName(audioPath) + ".peaks");

    private static sbyte Normalize(float value, float peak)
    {
        if (peak <= 0)
            return 0;
        int scaled = (int)Math.Round(value / peak * 127f);
        return (sbyte)Math.Clamp(scaled, -127, 127);
    }
}
