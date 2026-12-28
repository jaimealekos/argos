using System.Diagnostics;
using System.Globalization;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Guarda y borra las grabaciones de una colección en `_argos\audio`.</summary>
public sealed class RecordingService
{
    private const int AacBitrate = 64000;
    private const string TrashFolderName = "papelera";

    private readonly CollectionSession _session;

    /// <summary>Crea el servicio sobre la sesión de colección abierta.</summary>
    public RecordingService(CollectionSession session)
        => _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Crea un grabador; sin fuente usa el micrófono por defecto.</summary>
    public VoiceRecorder CreateRecorder(IAudioSource? source = null)
        => new(source ?? AudioSources.DefaultMicrophone());

    /// <summary>
    /// Convierte el WAV temporal a AAC `.m4a` (o lo deja en WAV si Media Foundation no
    /// está disponible), lo mueve a `_argos\audio` y añade la fila. Devuelve el id.
    /// </summary>
    public long Save(long photoId, string tempWavPath, TimeSpan duration)
    {
        if (tempWavPath is null)
            throw new ArgumentNullException(nameof(tempWavPath));
        if (!File.Exists(tempWavPath))
            throw new FileNotFoundException("No se encuentra el WAV temporal de la grabación.", tempWavPath);

        string audioDir = _session.AudioDir;
        string baseName = photoId.ToString(CultureInfo.InvariantCulture) + "-" +
            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        string target = UniquePath(Path.Combine(audioDir, baseName + ".m4a"));
        if (TryConvertToAac(tempWavPath, target))
        {
            File.Delete(tempWavPath);
        }
        else
        {
            target = UniquePath(Path.Combine(audioDir, baseName + ".wav"));
            File.Move(tempWavPath, target);
        }

        string fileName = Path.GetFileName(target);
        int durationMs = (int)Math.Round(duration.TotalMilliseconds);
        return _session.Db.Catalog.AddRecording(photoId, fileName, durationMs);
    }

    /// <summary>Ruta completa del fichero de una grabación.</summary>
    public string AbsolutePath(Recording recording)
    {
        if (recording is null)
            throw new ArgumentNullException(nameof(recording));
        return Path.Combine(_session.AudioDir, recording.FileName);
    }

    /// <summary>
    /// Quita la fila (deshacible) y mueve el fichero a `_argos\audio\papelera`
    /// (no se borra). Un solo `Undo` restaura la fila y devuelve el fichero.
    /// </summary>
    public void Delete(long recordingId)
    {
        Recording recording = _session.Db.Catalog.GetRecording(recordingId)
            ?? throw new InvalidOperationException($"No existe la grabación {recordingId}.");

        string audioDir = _session.AudioDir;
        string original = Path.Combine(audioDir, recording.FileName);
        string trash = UniquePath(Path.Combine(audioDir, TrashFolderName, recording.FileName));

        using (_session.Db.Undo.BeginGroup("Borrar grabación"))
        {
            if (File.Exists(original))
            {
                MoveFile(original, trash);
                _session.Db.Undo.Push("Mover grabación a la papelera",
                    () => MoveFile(trash, original),
                    () => MoveFile(original, trash));
            }

            _session.Db.Catalog.DeleteRecording(recordingId);
        }
    }

    private static bool TryConvertToAac(string tempWavPath, string targetPath)
    {
        try
        {
            MediaFoundationApi.Startup();
            using var reader = new WaveFileReader(tempWavPath);
            MediaFoundationEncoder.EncodeToAac(reader, targetPath, AacBitrate);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"No se pudo convertir a AAC '{tempWavPath}'; se guarda en WAV. {ex.Message}");
            if (File.Exists(targetPath))
                File.Delete(targetPath);
            return false;
        }
    }

    private static void MoveFile(string source, string destination)
    {
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.Move(source, destination);
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
            return path;

        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int index = 1; ; index++)
        {
            string candidate = Path.Combine(directory,
                name + "-" + index.ToString(CultureInfo.InvariantCulture) + extension);
            if (!File.Exists(candidate))
                return candidate;
        }
    }
}
