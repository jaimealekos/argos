using System.IO;
using NAudio.Lame;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Codifica un tramo de PCM a MP3 para trocear una entrevista.</summary>
public interface IInterviewMp3Encoder
{
    /// <summary>Codifica el tramo del WAV a un MP3 CBR 320 kbps con el mismo formato.</summary>
    void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format, string outputPath);
}

/// <summary>Codificador LAME incluido en NAudio.Lame.</summary>
internal sealed class LameInterviewMp3Encoder : IInterviewMp3Encoder
{
    /// <summary>Bitrate constante de los MP3 de entrevista.</summary>
    public const int BitrateKbps = 320;

    /// <inheritdoc />
    public void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format, string outputPath)
    {
        if (byteLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(byteLength), "El tramo no tiene audio.");

        var waveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
        using var input = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        input.Position = dataOffset;
        using var output = new LameMP3FileWriter(outputPath, waveFormat, BitrateKbps);

        byte[] buffer = new byte[64 * 1024];
        long remaining = byteLength;
        while (remaining > 0)
        {
            int wanted = (int)Math.Min(buffer.Length, remaining);
            int read = input.Read(buffer, 0, wanted);
            if (read <= 0)
                break;
            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }
}
