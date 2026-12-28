using System.IO;
using System.Text;

namespace Argos.Core.Audio;

/// <summary>WAV PCM abierto para trocear: formato, desplazamiento y longitud real de los datos.</summary>
internal sealed class WavPcmFile
{
    private WavPcmFile(WaveFormatInfo format, long dataOffset, long dataLength)
    {
        Format = format;
        DataOffset = dataOffset;
        DataLength = dataLength;
    }

    /// <summary>Formato de las muestras.</summary>
    public WaveFormatInfo Format { get; }

    /// <summary>Posición del primer byte de audio en el fichero.</summary>
    public long DataOffset { get; }

    /// <summary>Bytes de audio reales, sin cabecera.</summary>
    public long DataLength { get; }

    /// <summary>Bytes de audio por segundo.</summary>
    public long ByteRate => Format.SampleRate * Format.Channels * (Format.BitsPerSample / 8);

    /// <summary>Duración real del audio en milisegundos.</summary>
    public long DurationMs => ByteRate <= 0 ? 0 : DataLength * 1000 / ByteRate;

    /// <summary>Abre el WAV y repara las longitudes declaradas si no coinciden con el fichero.</summary>
    public static WavPcmFile OpenAndRepair(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));
        if (!File.Exists(path))
            throw new FileNotFoundException("No se encuentra el WAV de la grabación.", path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length < 44)
            throw new InvalidDataException("El WAV de la grabación está vacío o incompleto.");

        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "RIFF")
            throw new InvalidDataException("El fichero no tiene cabecera RIFF.");

        uint riffSize = reader.ReadUInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
            throw new InvalidDataException("El fichero no es un WAV.");

        WaveFormatInfo? format = null;
        long dataHeaderPosition = -1;
        long dataOffset = -1;
        uint declaredDataSize = 0;

        while (stream.Position + 8 <= stream.Length)
        {
            string chunkId = new(reader.ReadChars(4));
            uint chunkSize = reader.ReadUInt32();
            long chunkStart = stream.Position;

            if (chunkId == "fmt ")
            {
                if (chunkSize < 16)
                    throw new InvalidDataException("La cabecera de formato del WAV está incompleta.");
                ushort audioFormat = reader.ReadUInt16();
                ushort channels = reader.ReadUInt16();
                int sampleRate = reader.ReadInt32();
                reader.ReadInt32(); // byteRate declarado: se recalcula
                reader.ReadUInt16(); // blockAlign declarado
                ushort bits = reader.ReadUInt16();
                if (audioFormat != 1 || channels == 0 || sampleRate <= 0 || bits % 8 != 0 || bits == 0)
                    throw new InvalidDataException("El WAV no es PCM de 8, 16, 24 o 32 bits.");
                format = new WaveFormatInfo(sampleRate, channels, bits);
            }
            else if (chunkId == "data")
            {
                dataHeaderPosition = chunkStart - 4;
                dataOffset = chunkStart;
                declaredDataSize = chunkSize;
                break;
            }

            long next = chunkStart + chunkSize + (chunkSize & 1);
            if (next <= chunkStart || next > stream.Length)
                break;
            stream.Position = next;
        }

        if (format is null)
            throw new InvalidDataException("El WAV no tiene bloque de formato.");
        if (dataOffset < 0)
            throw new InvalidDataException("El WAV no tiene bloque de datos.");

        long actualDataSize = stream.Length - dataOffset;
        if (actualDataSize < 0)
            actualDataSize = 0;

        bool broken = declaredDataSize != actualDataSize || riffSize != stream.Length - 8;
        if (broken)
        {
            stream.Position = 4;
            using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
            writer.Write((uint)(stream.Length - 8));
            stream.Position = dataHeaderPosition + 4;
            writer.Write((uint)actualDataSize);
            writer.Flush();
        }

        // La cabecera reparada se queda en disco antes de leer los trozos.
        stream.Flush(flushToDisk: true);
        return new WavPcmFile(format, dataOffset, actualDataSize);
    }
}
