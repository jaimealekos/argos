using Argos.Transcriber.Speech;
using NAudio.Wave;

namespace Argos.Transcriber;

/// <summary>Decodifica cualquier audio legible por Media Foundation a PCM mono de 16 kHz.</summary>
internal static class AudioDecoder
{
    /// <summary>Lee el fichero entero ya convertido al formato interno de Whisper.</summary>
    public static float[] ReadMono16k(string path)
    {
        if (!File.Exists(path))
            throw new TranscriptionException($"No se encuentra el audio «{path}».", new FileNotFoundException(null, path));

        try
        {
            using var reader = new MediaFoundationReader(path);
            using var resampler = new MediaFoundationResampler(reader, new WaveFormat(AudioFormat.SampleRate, 16, 1));
            ISampleProvider provider = resampler.ToSampleProvider();
            var samples = new List<float>();
            var buffer = new float[AudioFormat.SampleRate];
            int read;
            while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                    samples.Add(buffer[i]);
            }

            return samples.ToArray();
        }
        catch (TranscriptionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranscriptionException(
                $"No se ha podido leer el audio «{Path.GetFileName(path)}»: {ex.Message}", ex);
        }
    }
}
