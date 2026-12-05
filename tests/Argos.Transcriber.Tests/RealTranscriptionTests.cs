using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Argos.Transcriber.Protocol;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.Transcriber.Tests;

/// <summary>
/// Prueba real con el modelo de Whisper: voz sintética en español. Se salta sola si los modelos
/// no están en el repositorio o si el ejecutable del transcriptor no se ha compilado.
/// </summary>
public class RealTranscriptionTests
{
    [Fact]
    public async Task ASyntheticSpanishMp3SaysCasaPuebloAndAbuela()
    {
        string? root = FindRepositoryRoot();
        if (root is null)
            Assert.Skip("No encuentro models\\whisper del repositorio; se salta la prueba real.");

        string model = Path.Combine(root, "models", "whisper", "ggml-large-v3.bin");
        string vad = Path.Combine(root, "models", "whisper", "ggml-silero-v6.2.0.bin");
        string executable = Path.Combine(AppContext.BaseDirectory, "argos-transcriber.exe");
        if (!File.Exists(model) || !File.Exists(vad) || !File.Exists(executable))
            Assert.Skip("Faltan el modelo o argos-transcriber.exe; se salta la prueba real.");

        string temp = Path.Combine(Path.GetTempPath(), "argos-transcriber-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string mp3 = Path.Combine(temp, "voz.mp3");
            if (!TryCreateSpeechMp3(mp3))
                Assert.Skip("No hay voz «Microsoft Helena Desktop» en este equipo; se salta la prueba real.");

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    StandardInputEncoding = new UTF8Encoding(false),
                },
            };
            process.StartInfo.ArgumentList.Add("--model");
            process.StartInfo.ArgumentList.Add(model);
            process.StartInfo.ArgumentList.Add("--vad");
            process.StartInfo.ArgumentList.Add(vad);
            process.Start();

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
            Send(process, new InfoRequest(1));
            InfoResponse info = (InfoResponse)await ReadFinalAsync(process, 1, timeout.Token);
            Assert.Contains(info.Device, new[] { "Vulkan", "CPU" });

            Send(process, new TranscribeRequest(2, mp3, "es"));
            TranscribedResponse transcript = (TranscribedResponse)await ReadFinalAsync(process, 2, timeout.Token);
            Assert.False(transcript.NoSpeech);

            string text = string.Join(" ", transcript.Segments.Select(segment => segment.Text))
                .ToLowerInvariant();
            Assert.Contains("casa", text, StringComparison.Ordinal);
            Assert.Contains("pueblo", text, StringComparison.Ordinal);
            Assert.Contains("abuela", text, StringComparison.Ordinal);

            Send(process, new ShutdownRequest(3));
            await ReadFinalAsync(process, 3, timeout.Token);
            Assert.True(info.Device is "Vulkan" or "CPU");
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (IOException)
            {
                // Un fichero aún bloqueado no debe hacer fallar la prueba.
            }
        }
    }

    private static void Send(Process process, TranscriberRequest request)
    {
        process.StandardInput.WriteLine(TranscoderLine(request));
        process.StandardInput.Flush();
    }

    private static string TranscoderLine(TranscriberRequest request) => TranscriberWireCodec.EncodeRequest(request);

    private static async Task<TranscriberResponse> ReadFinalAsync(Process process, long id, CancellationToken ct)
    {
        while (true)
        {
            string? line = await process.StandardOutput.ReadLineAsync(ct);
            if (line is null)
                throw new InvalidOperationException(
                    "El transcriptor terminó antes de responder: " + process.StandardError.ReadToEnd());

            using JsonDocument document = JsonDocument.Parse(line);
            if (!document.RootElement.TryGetProperty("id", out JsonElement value) ||
                !value.TryGetInt64(out long found) || found != id)
                continue;

            string op = id == 1 ? "info" : id == 3 ? "shutdown" : "transcribe";
            TranscriberResponse response = TranscriberWireCodec.DecodeResponse(line, op);
            if (response is ProgressResponse)
                continue;
            if (response is ErrorResponse error)
                throw new InvalidOperationException(error.Message);
            return response;
        }
    }

    private static bool TryCreateSpeechMp3(string mp3Path)
    {
        string wavPath = Path.ChangeExtension(mp3Path, ".wav");
        string script = string.Join("; ",
            "Add-Type -AssemblyName System.Speech",
            "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer",
            "$voices = $s.GetInstalledVoices() | ForEach-Object { $_.VoiceInfo.Name }",
            "if ($voices -notcontains 'Microsoft Helena Desktop') { exit 3 }",
            "$s.SelectVoice('Microsoft Helena Desktop')",
            "$f = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo 16000, ([System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen), ([System.Speech.AudioFormat.AudioChannel]::Mono)",
            "$s.SetOutputToWaveFile('" + wavPath.Replace("'", "''") + "', $f)",
            "$s.Speak('Esta es la casa del pueblo de la abuela')",
            "$s.Dispose()");

        using var powershell = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script },
        });
        if (powershell is null)
            return false;
        powershell.WaitForExit();
        if (powershell.ExitCode != 0 || !File.Exists(wavPath))
            return false;

        using (var reader = new WaveFileReader(wavPath))
        using (var writer = new LameMP3FileWriter(mp3Path, reader.WaveFormat, 128))
            reader.CopyTo(writer);
        File.Delete(wavPath);
        return true;
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "models", "whisper", "ggml-large-v3.bin")))
                return directory.FullName;
            directory = directory.Parent;
        }

        return null;
    }
}
