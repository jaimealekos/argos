using System.Diagnostics;
using System.IO;
using System.Globalization;
using Argos.Core.Collections;
using Argos.Core.Storage;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>No se pudo trocear o codificar una grabación; el WAV y el diario quedan intactos.</summary>
public sealed class InterviewProcessingException : Exception
{
    /// <summary>Crea la excepción con un mensaje de usuario.</summary>
    public InterviewProcessingException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Resumen de una grabación troceada.</summary>
/// <param name="PhotoIds">Fotos que han recibido alguna nota, sin repetir (tarea 158).</param>
public sealed record InterviewProcessingResult(int Segments, int Recordings, long DurationMs,
    IReadOnlyList<long> PhotoIds);

/// <summary>
/// Trocea una grabación de entrevista por las fotos de su diario, codifica cada tramo a MP3 y
/// lo da de alta en `recordings`. Solo borra el WAV y el diario cuando todo ha ido bien.
/// </summary>
public sealed class InterviewAudioProcessor
{
    /// <summary>Un tramo más corto que esto no se guarda aparte.</summary>
    public const long MinSegmentMs = 1000;

    /// <summary>Tolerancia al comprobar que el MP3 dura lo que su tramo (± por el relleno de LAME).</summary>
    private const long Mp3DurationToleranceMs = 200;

    private readonly CollectionSession _session;
    private readonly IInterviewMp3Encoder _encoder;

    /// <summary>Crea el procesador sobre la sesión escribible.</summary>
    public InterviewAudioProcessor(CollectionSession session, IInterviewMp3Encoder? encoder = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _encoder = encoder ?? new LameInterviewMp3Encoder();
    }

    /// <summary>
    /// Trocea <paramref name="wavPath"/> según <paramref name="journalPath"/>. Si el diario no
    /// tiene `stop`, el final es la longitud real del WAV y se repara su cabecera.
    /// </summary>
    public InterviewProcessingResult Process(string wavPath, string journalPath,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wavPath);
        ArgumentNullException.ThrowIfNull(journalPath);
        if (!File.Exists(wavPath))
            throw new FileNotFoundException("No encuentro el WAV de la grabación.", wavPath);
        if (!File.Exists(journalPath))
            throw new FileNotFoundException("No encuentro el diario de la grabación.", journalPath);

        string grabbingDir = Path.GetDirectoryName(wavPath) ?? string.Empty;
        var parts = new List<(Segment Segment, string FinalPath, string PartPath)>();
        try
        {
            WavPcmFile wav = WavPcmFile.OpenAndRepair(wavPath);
            InterviewJournalData journal = InterviewJournal.Read(journalPath);
            long endMs = journal.StopMs is long stop
                ? Math.Min(Math.Max(0, stop), wav.DurationMs)
                : wav.DurationMs;

            List<Segment> segments = MergeShort(BuildSegments(journal.Photos, endMs));
            if (segments.Count == 0)
            {
                DeleteSources(wavPath, journalPath);
                progress?.Report(1);
                return new InterviewProcessingResult(0, 0, 0, Array.Empty<long>());
            }

            DateTime startLocal = InterviewRecordingFiles.RecordingStart(wavPath);
            long sessionId = new DateTimeOffset(startLocal).ToUnixTimeSeconds();
            string audioDir = _session.AudioDir;

            for (int index = 0; index < segments.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Segment segment = segments[index];
                string finalPath = FinalPath(audioDir, segment, startLocal);
                string partPath = finalPath + "." + Guid.NewGuid().ToString("N") + ".part";
                long startByte = AlignDown(segment.StartMs * wav.ByteRate / 1000, wav.Format);
                long endByte = Math.Min(wav.DataLength, AlignDown(segment.EndMs * wav.ByteRate / 1000, wav.Format));
                if (endByte <= startByte)
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
                _encoder.Encode(wavPath, wav.DataOffset + startByte, endByte - startByte, wav.Format, partPath);
                VerifyMp3(partPath, segment.EndMs - segment.StartMs);
                parts.Add((segment, finalPath, partPath));
                progress?.Report(parts.Count / (double)segments.Count * 0.9);
            }

            // La publicación (mover los MP3 y dar de alta las filas) no se cancela a medias: si algo
            // falla, se deshace lo hecho y el WAV vuelve a quedar pendiente sin duplicar con _bis.
            cancellationToken.ThrowIfCancellationRequested();
            int recordings = 0;
            var photoIds = new List<long>();
            var published = new List<(string FinalPath, long? RecordingId)>();
            try
            {
                foreach (var part in parts)
                {
                    File.Move(part.PartPath, part.FinalPath);
                    published.Add((part.FinalPath, null));
                }

                for (int index = 0; index < parts.Count; index++)
                {
                    Segment segment = parts[index].Segment;
                    if (segment.PhotoId is not long photoId)
                        continue;

                    long createdUtc = new DateTimeOffset(StartOfSegment(startLocal, segment.StartMs)).ToUnixTimeSeconds();
                    long recordingId;
                    lock (CatalogGate.Lock)
                    {
                        recordingId = _session.Db.Catalog.AddRecording(photoId,
                            Path.GetFileName(parts[index].FinalPath),
                            (int)Math.Max(0, segment.EndMs - segment.StartMs), createdUtc);
                        _session.Db.Catalog.SetRecordingSession(recordingId, sessionId);
                    }
                    published[index] = (parts[index].FinalPath, recordingId);
                    recordings++;
                    if (!photoIds.Contains(photoId))
                        photoIds.Add(photoId);
                }

                foreach (var part in parts)
                    VerifyMp3(part.FinalPath, part.Segment.EndMs - part.Segment.StartMs);

                // La onda es un extra: si no se puede calcular, el troceado ya está hecho y se sigue.
                // Se calcula antes de borrar el WAV para que la recuperación termine con los ficheros
                // fuente ya fuera: quien vigile su desaparición no debe ver el proceso a medias.
                foreach (var part in parts)
                {
                    try
                    {
                        WaveformPeaks.GetOrCompute(audioDir, part.FinalPath, CancellationToken.None);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Trace.TraceWarning($"No puedo calcular la onda de «{part.FinalPath}»: {ex.Message}");
                    }
                }

                DeleteSources(wavPath, journalPath);
            }
            catch
            {
                RollbackPublished(published);
                throw;
            }

            progress?.Report(1);
            return new InterviewProcessingResult(parts.Count, recordings,
                parts.Sum(part => part.Segment.EndMs - part.Segment.StartMs), photoIds);
        }
        catch (OperationCanceledException)
        {
            DeleteParts(parts);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DeleteParts(parts);
            string folder = Path.GetDirectoryName(wavPath) ?? grabbingDir;
            throw new InterviewProcessingException(
                $"No se pudo convertir la grabación a MP3: {ex.Message}. " +
                $"La grabación sigue a salvo en «{folder}» y se reintentará al abrir la colección.", ex);
        }
    }

    private static List<Segment> BuildSegments(IReadOnlyList<InterviewPhotoEvent> photos, long endMs)
    {
        var segments = new List<Segment>();
        long cursor = 0;
        for (int index = 0; index < photos.Count; index++)
        {
            InterviewPhotoEvent photo = photos[index];
            long start = Math.Clamp(photo.Ms, cursor, endMs);
            if (start > cursor)
                segments.Add(new Segment(null, null, cursor, start));

            long next = index + 1 < photos.Count ? Math.Clamp(photos[index + 1].Ms, start, endMs) : endMs;
            if (next > start)
                segments.Add(new Segment(photo.PhotoId, photo.RelPath, start, next));
            cursor = Math.Max(cursor, next);
        }

        if (cursor < endMs)
            segments.Add(new Segment(null, null, cursor, endMs));
        return segments;
    }

    private static List<Segment> MergeShort(List<Segment> segments)
    {
        var merged = new List<Segment>();
        for (int index = 0; index < segments.Count; index++)
        {
            Segment segment = segments[index];
            bool shortSegment = segment.EndMs - segment.StartMs < MinSegmentMs;
            if (shortSegment && segments.Count > 1)
            {
                if (merged.Count > 0)
                {
                    merged[^1] = merged[^1] with { EndMs = segment.EndMs };
                }
                else if (index + 1 < segments.Count)
                {
                    segments[index + 1] = segments[index + 1] with { StartMs = segment.StartMs };
                }
                else
                {
                    merged.Add(segment);
                }
            }
            else
            {
                merged.Add(segment);
            }
        }

        return merged.Where(segment => segment.EndMs > segment.StartMs).ToList();
    }

    private string FinalPath(string audioDir, Segment segment, DateTime startLocal)
    {
        string? relPath = segment.RelPath;
        if (string.IsNullOrWhiteSpace(relPath) && segment.PhotoId is long photoId)
        {
            lock (CatalogGate.Lock)
                relPath = _session.Db.Catalog.GetPhoto(photoId)?.RelPath;
        }

        string baseName;
        string directory = audioDir;
        if (segment.PhotoId is long id)
        {
            baseName = string.IsNullOrWhiteSpace(relPath)
                ? "foto-" + id.ToString(CultureInfo.InvariantCulture)
                : Path.GetFileNameWithoutExtension(relPath);
        }
        else
        {
            baseName = "entrevista";
            directory = Path.Combine(audioDir, "sin-foto");
        }

        string mark = StartOfSegment(startLocal, segment.StartMs)
            .ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        return UniquePath(directory, baseName, mark);
    }

    private static string UniquePath(string directory, string baseName, string mark)
    {
        string first = Path.Combine(directory, $"{baseName}_{mark}.mp3");
        if (!File.Exists(first))
            return first;

        string bis = Path.Combine(directory, $"{baseName}_{mark}_bis.mp3");
        if (!File.Exists(bis))
            return bis;

        for (int number = 2; ; number++)
        {
            string candidate = Path.Combine(directory,
                $"{baseName}_{mark}_bis{number.ToString(CultureInfo.InvariantCulture)}.mp3");
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    private static void VerifyMp3(string path, long expectedMs)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            throw new InvalidDataException($"No se creó el MP3 «{Path.GetFileName(path)}».");
        if (file.Length <= 0)
            throw new InvalidDataException($"El MP3 «{Path.GetFileName(path)}» está vacío.");

        long durationMs;
        try
        {
            using var reader = new Mp3FileReader(path);
            durationMs = (long)reader.TotalTime.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException(
                $"No se pudo leer la duración del MP3 «{Path.GetFileName(path)}»: {ex.Message}", ex);
        }

        if (Math.Abs(durationMs - expectedMs) > Mp3DurationToleranceMs)
        {
            throw new InvalidDataException(
                $"El MP3 «{Path.GetFileName(path)}» dura {durationMs} ms y su tramo {expectedMs} ms.");
        }
    }

    private void RollbackPublished(IReadOnlyList<(string FinalPath, long? RecordingId)> published)
    {
        foreach ((string finalPath, long? recordingId) in published)
        {
            if (recordingId is long id)
            {
                try
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.DeleteRecording(id);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No se pudo deshacer la grabación {id}: {ex.Message}");
                }
            }

            try
            {
                if (File.Exists(finalPath))
                    File.Delete(finalPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"No se pudo borrar el MP3 «{finalPath}» al deshacer: {ex.Message}");
            }
        }
    }

    private static DateTime StartOfSegment(DateTime startLocal, long offsetMs) =>
        startLocal.AddMilliseconds(Math.Max(0, offsetMs));

    private static long AlignDown(long value, WaveFormatInfo format)
    {
        long blockAlign = Math.Max(1, format.Channels * (format.BitsPerSample / 8));
        return value - value % blockAlign;
    }

    private static void DeleteParts(IEnumerable<(Segment Segment, string FinalPath, string PartPath)> parts)
    {
        foreach ((_, _, string partPath) in parts)
        {
            try
            {
                if (File.Exists(partPath))
                    File.Delete(partPath);
            }
            catch (IOException)
            {
                // Un temporal bloqueado no debe ocultar el error original.
            }
        }
    }

    private static void DeleteSources(string wavPath, string journalPath)
    {
        // El diario se borra primero: si falla, el WAV sigue intacto y el reintento lo recupera.
        if (File.Exists(journalPath))
            File.Delete(journalPath);

        // Si el WAV no se puede borrar, el audio ya está en los MP3 y no se deshace nada.
        try
        {
            if (File.Exists(wavPath))
                File.Delete(wavPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No se pudo borrar el WAV «{wavPath}»: {ex.Message}");
        }
    }

    private sealed record Segment(long? PhotoId, string? RelPath, long StartMs, long EndMs);
}
