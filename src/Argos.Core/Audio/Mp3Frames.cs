using System.IO;

namespace Argos.Core.Audio;

/// <summary>Una trama MPEG dentro de un fichero.</summary>
internal sealed record Mp3FrameRange(long Offset, int Length);

/// <summary>Datos de un MP3 leídos trama a trama, sin interpretar el audio.</summary>
internal sealed class Mp3FileInfo
{
    public required int SampleRate { get; init; }
    public required int Channels { get; init; }
    public required int SamplesPerFrame { get; init; }
    public required IReadOnlyList<Mp3FrameRange> Frames { get; init; }

    /// <summary>Duración aproximada por el número de tramas de audio.</summary>
    public long DurationMs => (long)Math.Round(Frames.Count * (double)SamplesPerFrame / SampleRate * 1000);
}

/// <summary>
/// Lee y escribe las tramas MPEG de un MP3 sin recodificar. Se usa para partir y unir notas:
/// el corte cae en la trama más cercana y las tramas se copian tal cual, sin ID3.
/// </summary>
internal static class Mp3Frames
{
    private static readonly int[] BitratesMpeg1Layer3 =
        { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };

    private static readonly int[] BitratesMpeg2Layer3 =
        { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };

    private static readonly int[] SampleRatesMpeg1 = { 44100, 48000, 32000 };
    private static readonly int[] SampleRatesMpeg2 = { 22050, 24000, 16000 };
    private static readonly int[] SampleRatesMpeg25 = { 11025, 12000, 8000 };

    /// <summary>Lee las tramas de audio de un MP3; lanza si no hay ninguna legible.</summary>
    public static Mp3FileInfo Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        long position = SkipId3v2(stream, length);
        var frames = new List<Mp3FrameRange>();
        int sampleRate = 0;
        int channels = 0;
        int samplesPerFrame = 0;
        bool first = true;
        byte[] header = new byte[4];

        while (position + 4 <= length)
        {
            stream.Position = position;
            if (stream.Read(header, 0, 4) < 4)
                break;

            if (!TryParseHeader(header, out int frameLength, out int rate, out int channelCount, out int samples)
                || position + frameLength > length)
            {
                position++;
                continue;
            }

            bool metadata = first && HasXingHeader(stream, position, frameLength);
            first = false;
            if (!metadata)
            {
                frames.Add(new Mp3FrameRange(position, frameLength));
                if (sampleRate == 0)
                {
                    sampleRate = rate;
                    channels = channelCount;
                    samplesPerFrame = samples;
                }
            }

            position += frameLength;
        }

        if (frames.Count == 0)
        {
            throw new InvalidDataException(
                $"El MP3 «{Path.GetFileName(path)}» no tiene tramas legibles; puede estar corrupto.");
        }

        return new Mp3FileInfo
        {
            SampleRate = sampleRate,
            Channels = channels,
            SamplesPerFrame = samplesPerFrame,
            Frames = frames,
        };
    }

    /// <summary>
    /// Copia un rango de tramas de audio a un MP3 nuevo, sin ID3. El corte cae entre tramas: la
    /// reserva de bits de MP3 puede dejar un zumbido de milisegundos en el empalme, pero es el precio
    /// de no recodificar (y de que las tramas copiadas sean idénticas a las del original).
    /// </summary>
    public static void WriteFrameRange(string sourcePath, Mp3FileInfo info, int firstFrame, int frameCount,
        string outputPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(outputPath);

        if (firstFrame < 0 || frameCount < 0 || firstFrame + frameCount > info.Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(firstFrame), "El rango de tramas se sale del MP3.");

        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        CopyFrames(input, output, info.Frames, firstFrame, frameCount);
    }

    /// <summary>
    /// Encadena las tramas de audio de dos MP3 en uno nuevo, sin ID3. Como en
    /// <see cref="WriteFrameRange"/>, el empalme puede perder la reserva de bits de la última trama
    /// de la primera nota (un chasquido brevísimo) a cambio de no recodificar nada.
    /// </summary>
    public static void Concatenate(string outputPath,
        (string Path, Mp3FileInfo Info) first, (string Path, Mp3FileInfo Info) second)
    {
        ArgumentNullException.ThrowIfNull(outputPath);

        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        foreach ((string path, Mp3FileInfo info) in new[] { first, second })
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            CopyFrames(input, output, info.Frames, 0, info.Frames.Count);
        }
    }

    private static void CopyFrames(Stream input, Stream output, IReadOnlyList<Mp3FrameRange> frames, int first, int count)
    {
        byte[] buffer = new byte[64 * 1024];
        for (int index = first; index < first + count; index++)
        {
            Mp3FrameRange frame = frames[index];
            input.Position = frame.Offset;
            int remaining = frame.Length;
            while (remaining > 0)
            {
                int read = input.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                if (read <= 0)
                    throw new InvalidDataException("El MP3 se cortó al copiar sus tramas.");
                output.Write(buffer, 0, read);
                remaining -= read;
            }
        }
    }

    private static long SkipId3v2(Stream stream, long length)
    {
        if (length < 10)
            return 0;

        stream.Position = 0;
        Span<byte> header = stackalloc byte[10];
        if (stream.Read(header) < 10 || header[0] != 'I' || header[1] != 'D' || header[2] != '3')
            return 0;

        int size = (header[6] & 0x7F) << 21 | (header[7] & 0x7F) << 14 | (header[8] & 0x7F) << 7 | (header[9] & 0x7F);
        long offset = 10 + size;
        if ((header[5] & 0x10) != 0)
            offset += 10;
        return Math.Min(offset, length);
    }

    private static bool HasXingHeader(Stream stream, long position, int frameLength)
    {
        int length = Math.Min(frameLength, 64);
        byte[] buffer = new byte[length];
        stream.Position = position;
        int read = stream.Read(buffer, 0, length);
        return IndexOf(buffer, read, "Xing"u8) >= 0 || IndexOf(buffer, read, "Info"u8) >= 0;
    }

    private static int IndexOf(byte[] haystack, int length, ReadOnlySpan<byte> needle)
    {
        for (int index = 0; index <= length - needle.Length; index++)
        {
            if (haystack.AsSpan(index, needle.Length).SequenceEqual(needle))
                return index;
        }
        return -1;
    }

    private static bool TryParseHeader(ReadOnlySpan<byte> header, out int frameLength, out int sampleRate,
        out int channels, out int samplesPerFrame)
    {
        frameLength = 0;
        sampleRate = 0;
        channels = 0;
        samplesPerFrame = 0;

        if (header[0] != 0xFF || (header[1] & 0xE0) != 0xE0)
            return false;

        int version = (header[1] >> 3) & 0x03;
        int layer = (header[1] >> 1) & 0x03;
        if (version == 1 || layer != 1)
            return false;

        int bitrateIndex = (header[2] >> 4) & 0x0F;
        int rateIndex = (header[2] >> 2) & 0x03;
        if (bitrateIndex is 0 or 15 || rateIndex == 3)
            return false;

        bool mpeg1 = version == 3;
        int[] bitrates = mpeg1 ? BitratesMpeg1Layer3 : BitratesMpeg2Layer3;
        int[] rates = version switch
        {
            3 => SampleRatesMpeg1,
            2 => SampleRatesMpeg2,
            _ => SampleRatesMpeg25,
        };

        int bitrate = bitrates[bitrateIndex] * 1000;
        sampleRate = rates[rateIndex];
        int padding = (header[2] >> 1) & 0x01;
        if (bitrate <= 0 || sampleRate <= 0)
            return false;

        frameLength = (mpeg1 ? 144 : 72) * bitrate / sampleRate + padding;
        if (frameLength < 4)
            return false;

        samplesPerFrame = mpeg1 ? 1152 : 576;
        channels = (header[3] >> 6) == 3 ? 1 : 2;
        return true;
    }
}
