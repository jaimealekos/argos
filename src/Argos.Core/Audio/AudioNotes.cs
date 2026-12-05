using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Argos.Core.Audio;

/// <summary>Una nota de audio con los datos que necesita la interfaz.</summary>
public sealed record AudioNote(Recording Recording, string AbsolutePath, string PhotoRelPath, string FolderRelPath,
    long DerivedSessionId, bool FileExists);

/// <summary>Fichero de audio de la colección que no tiene fila en `recordings`.</summary>
public sealed record OrphanAudioFile(string AbsolutePath, string RelPath, TimeSpan Duration, DateTime StartedLocal,
    bool InSinFoto);

/// <summary>Resumen de las notas de audio de una colección.</summary>
public sealed record AudioNotesStats(int Notes, TimeSpan Total, int Photos, int Sessions, int Unlistened, int Pending);

/// <summary>Fotos afectadas por un cambio en las notas de audio.</summary>
public sealed class AudioNotesChangedEventArgs : EventArgs
{
    /// <summary>Crea el aviso con las fotos afectadas.</summary>
    public AudioNotesChangedEventArgs(IReadOnlyList<long> photoIds) => PhotoIds = photoIds;

    /// <summary>Ids de las fotos cuyas notas cambiaron.</summary>
    public IReadOnlyList<long> PhotoIds { get; }
}

/// <summary>
/// Datos y operaciones de Core sobre las notas de audio de una colección: títulos, escuchadas,
/// sesiones, mover, partir, unir, asignar audio sin foto, quitar de la lista y exportar.
/// </summary>
public sealed class AudioNotes
{
    /// <summary>Formato de la marca de tiempo visible de una nota.</summary>
    public const string StampFormat = "yyyy-MM-dd HH:mm:ss";

    private const string TrashFolderName = "papelera";
    private const string SinFotoFolderName = "sin-foto";
    private const string CsvHeader = "n;fichero_audio;foto;carpeta;fecha_grabacion;duracion;titulo;transcripcion";
    private const string MissingFileHint =
        " Usa «Quitar de la lista» o restáuralo desde _argos\\audio\\papelera.";

    private readonly CollectionSession _session;
    private readonly IInterviewMp3Encoder _encoder;

    /// <summary>Crea el servicio sobre la sesión de colección abierta.</summary>
    public AudioNotes(CollectionSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _encoder = new LameInterviewMp3Encoder();
    }

    /// <summary>Se dispara tras cada cambio, también al deshacer y rehacer.</summary>
    public event EventHandler<AudioNotesChangedEventArgs>? Changed;

    /// <summary>Todas las notas, por hora de comienzo.</summary>
    public IReadOnlyList<AudioNote> All()
    {
        IReadOnlyList<(Recording Recording, string PhotoRelPath, string FolderRelPath)> rows;
        lock (CatalogGate.Lock)
            rows = _session.Db.Catalog.GetRecordingRows();
        return BuildNotes(rows);
    }

    /// <summary>Notas de una foto, por hora de comienzo.</summary>
    public IReadOnlyList<AudioNote> ForPhoto(long photoId)
    {
        Recording[] recordings;
        string photoRelPath;
        string folderRelPath;
        lock (CatalogGate.Lock)
        {
            recordings = _session.Db.Catalog.GetRecordings(photoId)
                .OrderBy(recording => recording.CreatedUtc)
                .ThenBy(recording => recording.Id)
                .ToArray();
            Photo? photo = _session.Db.Catalog.GetPhoto(photoId);
            photoRelPath = photo?.RelPath ?? string.Empty;
            folderRelPath = photo is null
                ? string.Empty
                : _session.Db.Catalog.GetFolders().FirstOrDefault(folder => folder.Id == photo.FolderId)?.RelPath
                    ?? string.Empty;
        }

        IReadOnlyDictionary<long, long> sessions =
            AudioNoteSessions.Derive(recordings, AudioNoteSessions.DefaultGap);
        var notes = new List<AudioNote>(recordings.Length);
        foreach (Recording recording in recordings)
        {
            string absolute = Path.Combine(_session.AudioDir, recording.FileName);
            notes.Add(new AudioNote(recording, absolute, photoRelPath, folderRelPath,
                recording.SessionId ?? sessions[recording.Id], File.Exists(absolute)));
        }
        return notes;
    }

    /// <summary>Resumen de la colección.</summary>
    public AudioNotesStats Stats()
    {
        IReadOnlyList<AudioNote> notes = All();
        return new AudioNotesStats(
            notes.Count,
            TimeSpan.FromMilliseconds(notes.Sum(note => (long)note.Recording.DurationMs)),
            notes.Select(note => note.Recording.PhotoId).Distinct().Count(),
            notes.Select(note => note.DerivedSessionId).Distinct().Count(),
            notes.Count(note => note.Recording.ListenedUtc is null),
            notes.Count(note => note.Recording.TranscriptState == TranscriptState.Pending));
    }

    /// <summary>
    /// Ficheros de audio de `audio\` y `audio\sin-foto\` sin fila. No mira `grabando\`,
    /// `papelera\` ni `ondas\`.
    /// </summary>
    public IReadOnlyList<OrphanAudioFile> Orphans()
    {
        IReadOnlySet<string> known;
        string audioDir = _session.AudioDir;
        lock (CatalogGate.Lock)
        {
            known = new HashSet<string>(_session.Db.Catalog.GetAllRecordings().Select(r => r.FileName),
                StringComparer.OrdinalIgnoreCase);
        }

        var orphans = new List<OrphanAudioFile>();
        AddOrphans(audioDir, inSinFoto: false, known, orphans);
        AddOrphans(Path.Combine(audioDir, SinFotoFolderName), inSinFoto: true, known, orphans);
        return orphans
            .OrderBy(orphan => orphan.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Pone o quita el título de una nota; vacío o solo espacios lo quita. Deshacible.</summary>
    public void SetTitle(long recordingId, string? title)
    {
        string? value = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        long photoId;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Recording recording = _session.Db.Catalog.GetRecording(recordingId)
                ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
            photoId = recording.PhotoId;
            string? previous = recording.Title;
            if (string.Equals(previous, value, StringComparison.Ordinal))
                return;

            _session.Db.Catalog.SetRecordingTitle(recordingId, value);
            _session.Db.Undo.Push("Cambiar título de la nota",
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.SetRecordingTitle(recordingId, previous);
                    RaiseChanged(photoId);
                },
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.SetRecordingTitle(recordingId, value);
                    RaiseChanged(photoId);
                });
        }
        RaiseChanged(photoId);
    }

    /// <summary>Marca una nota como escuchada ahora si no lo estaba. No es deshacible.</summary>
    public void MarkListened(long recordingId)
    {
        long photoId;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Recording recording = _session.Db.Catalog.GetRecording(recordingId)
                ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
            if (recording.ListenedUtc is not null)
                return;
            photoId = recording.PhotoId;
            _session.Db.Catalog.SetRecordingListened(recordingId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        RaiseChanged(photoId);
    }

    /// <summary>Mueve una nota a otra foto sin renombrar el fichero. Deshacible.</summary>
    public void MoveToPhoto(long recordingId, long photoId)
    {
        long previousPhotoId;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Recording recording = _session.Db.Catalog.GetRecording(recordingId)
                ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
            if (_session.Db.Catalog.GetPhoto(photoId) is null)
                throw new InvalidOperationException($"No existe la foto {photoId}.");
            if (recording.PhotoId == photoId)
                return;

            previousPhotoId = recording.PhotoId;
            _session.Db.Catalog.SetRecordingPhoto(recordingId, photoId);
            _session.Db.Undo.Push("Mover nota a otra foto",
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.SetRecordingPhoto(recordingId, previousPhotoId);
                    RaiseChanged(previousPhotoId, photoId);
                },
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.SetRecordingPhoto(recordingId, photoId);
                    RaiseChanged(previousPhotoId, photoId);
                });
        }
        RaiseChanged(previousPhotoId, photoId);
    }

    /// <summary>Parte una nota en dos por <paramref name="at"/>, sin recodificar si es MP3.</summary>
    public (long First, long Second) Split(long recordingId, TimeSpan at)
    {
        Recording recording;
        string originalPath;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            recording = RequireRecording(recordingId);
            originalPath = Path.Combine(_session.AudioDir, recording.FileName);
            if (at <= TimeSpan.FromSeconds(1) || at >= TimeSpan.FromMilliseconds(recording.DurationMs - 1000))
                throw new ArgumentOutOfRangeException(nameof(at),
                    "El corte debe quedar a más de un segundo de los extremos.");
        }

        IReadOnlyList<TranscriptSegment> segments;
        lock (CatalogGate.Lock)
            segments = _session.Db.Catalog.GetTranscriptSegments(recordingId);

        SplitOutput output = ProduceSplit(originalPath, at);
        SplitState state;
        try
        {
            lock (CatalogGate.Lock)
            {
                Recording current = RequireRecording(recordingId);
                if (current.FileName != recording.FileName || current.CreatedUtc != recording.CreatedUtc)
                    throw new InvalidOperationException("La nota cambió mientras se partía; vuelve a intentarlo.");

                state = CommitSplit(current, originalPath, output, segments, at);
            }
        }
        catch
        {
            DeleteQuietly(output.FirstPath);
            DeleteQuietly(output.SecondPath);
            throw;
        }

        TryGeneratePeaks(state.FirstPath);
        TryGeneratePeaks(state.SecondPath);
        RaiseChanged(state.Original.PhotoId);
        return (state.First.Id, state.Second.Id);
    }

    /// <summary>Une una nota con la siguiente de su foto. Deshacible.</summary>
    public long MergeWithNext(long recordingId)
    {
        Recording first;
        Recording second;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            first = RequireRecording(recordingId);
            second = NextRecording(first)
                ?? throw new InvalidOperationException("No hay otra nota después en esta foto.");
        }

        return MergePair(first, second);
    }

    /// <summary>
    /// Une todas las notas indicadas en una sola, en el orden de la foto (hora de comienzo, id),
    /// aunque no sean contiguas. Un solo paso de deshacer. Devuelve el id de la nota resultante.
    /// </summary>
    public long MergeAll(IReadOnlyList<long> recordingIds)
    {
        ArgumentNullException.ThrowIfNull(recordingIds);
        if (recordingIds.Count < 2)
            throw new InvalidOperationException("Hacen falta al menos dos notas para unirlas.");

        Recording[] ordered;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            if (recordingIds.Distinct().Count() != recordingIds.Count)
                throw new InvalidOperationException("La lista de notas tiene identificadores repetidos.");

            ordered = recordingIds.Select(RequireRecording)
                .OrderBy(recording => recording.CreatedUtc)
                .ThenBy(recording => recording.Id)
                .ToArray();
            if (ordered.Any(recording => recording.PhotoId != ordered[0].PhotoId))
                throw new InvalidOperationException("Solo se pueden unir notas de la misma foto.");
        }

        long current = ordered[0].Id;
        using (_session.Db.Undo.BeginGroup($"Unir {ordered.Length} notas"))
        {
            for (int index = 1; index < ordered.Length; index++)
            {
                Recording first;
                Recording second;
                lock (CatalogGate.Lock)
                {
                    first = RequireRecording(current);
                    second = RequireRecording(ordered[index].Id);
                }

                current = MergePair(first, second);
            }
        }

        return current;
    }

    private long MergePair(Recording first, Recording second)
    {
        string firstPath = Path.Combine(_session.AudioDir, first.FileName);
        string secondPath = Path.Combine(_session.AudioDir, second.FileName);
        lock (CatalogGate.Lock)
        {
            RequireFile(first);
            RequireFile(second);
        }

        IReadOnlyList<TranscriptSegment> firstSegments;
        IReadOnlyList<TranscriptSegment> secondSegments;
        lock (CatalogGate.Lock)
        {
            firstSegments = _session.Db.Catalog.GetTranscriptSegments(first.Id);
            secondSegments = _session.Db.Catalog.GetTranscriptSegments(second.Id);
        }

        MergeOutput output = ProduceMerge(first, second, firstPath, secondPath);
        MergeState state;
        try
        {
            lock (CatalogGate.Lock)
                state = CommitMerge(first, second, firstPath, secondPath, output, firstSegments, secondSegments);
        }
        catch
        {
            DeleteQuietly(output.OutputPath);
            throw;
        }

        TryGeneratePeaks(state.OutputPath);
        RaiseChanged(state.New.PhotoId);
        return state.New.Id;
    }

    /// <summary>Borra una nota: la fila y el fichero a la papelera. Deshacible.</summary>
    public void Delete(long recordingId)
    {
        long photoId;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Recording recording = _session.Db.Catalog.GetRecording(recordingId)
                ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
            photoId = recording.PhotoId;
            IReadOnlyList<TranscriptSegment> segments = _session.Db.Catalog.GetTranscriptSegments(recordingId);
            string original = Path.Combine(_session.AudioDir, recording.FileName);
            string? trash = File.Exists(original) ? MoveToTrash(original) : null;

            try
            {
                _session.Db.Catalog.DeleteRecordingRow(recordingId);
            }
            catch
            {
                if (trash is not null)
                    RestoreFromTrash(trash, original);
                throw;
            }
            _session.Db.Undo.Push("Borrar nota",
                () =>
                {
                    lock (CatalogGate.Lock)
                    {
                        if (trash is not null)
                            RestoreFromTrash(trash, original);
                        try
                        {
                            _session.Db.Catalog.InsertRecordingRow(recording);
                            _session.Db.Catalog.ReplaceTranscriptSegments(recording.Id, segments);
                        }
                        catch
                        {
                            if (trash is not null)
                                MoveToTrash(original);
                            throw;
                        }
                    }
                    RaiseChanged(recording.PhotoId);
                },
                () =>
                {
                    lock (CatalogGate.Lock)
                    {
                        string? again = File.Exists(original) ? MoveToTrash(original) : null;
                        try
                        {
                            _session.Db.Catalog.DeleteRecordingRow(recordingId);
                        }
                        catch
                        {
                            if (again is not null)
                                RestoreFromTrash(again, original);
                            throw;
                        }
                    }
                    RaiseChanged(recording.PhotoId);
                });
        }
        RaiseChanged(photoId);
    }

    /// <summary>Borra varias notas en un solo paso de deshacer.</summary>
    public void DeleteMany(IReadOnlyList<long> recordingIds)
    {
        ArgumentNullException.ThrowIfNull(recordingIds);
        if (recordingIds.Count == 0)
            return;

        using (_session.Db.Undo.BeginGroup($"Borrar {recordingIds.Count} notas"))
        {
            foreach (long recordingId in recordingIds)
                Delete(recordingId);
        }
    }

    /// <summary>Mueve varias notas a otra foto en un solo paso de deshacer.</summary>
    public void MoveManyToPhoto(IReadOnlyList<long> recordingIds, long photoId)
    {
        ArgumentNullException.ThrowIfNull(recordingIds);
        if (recordingIds.Count == 0)
            return;

        using (_session.Db.Undo.BeginGroup($"Mover {recordingIds.Count} notas"))
        {
            foreach (long recordingId in recordingIds)
                MoveToPhoto(recordingId, photoId);
        }
    }

    /// <summary>Pone o quita el título de varias notas en un solo paso de deshacer.</summary>
    public void SetTitleMany(IReadOnlyList<long> recordingIds, string? title)
    {
        ArgumentNullException.ThrowIfNull(recordingIds);
        if (recordingIds.Count == 0)
            return;

        using (_session.Db.Undo.BeginGroup($"Poner título a {recordingIds.Count} notas"))
        {
            foreach (long recordingId in recordingIds)
                SetTitle(recordingId, title);
        }
    }

    /// <summary>Asigna un audio de `sin-foto\` a una foto: lo mueve y crea la fila. Deshacible.</summary>
    public long AssignOrphan(string absolutePath, long photoId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        string source = Path.GetFullPath(absolutePath);
        string sinFotoDir = Path.Combine(_session.AudioDir, SinFotoFolderName);
        if (!IsUnder(source, sinFotoDir))
            throw new InvalidOperationException(
                $"El fichero «{Path.GetFileName(source)}» no está en _argos\\audio\\sin-foto.");
        if (!File.Exists(source))
            throw new FileNotFoundException(
                $"No se encuentra el audio «{Path.GetFileName(source)}»; puede que se haya movido o borrado.", source);

        DateTime started = StartOfAudio(source);
        Recording recording;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Photo photo = _session.Db.Catalog.GetPhoto(photoId)
                ?? throw new InvalidOperationException($"No existe la foto {photoId}.");
            TimeSpan duration = ReadDuration(source);
            if (duration <= TimeSpan.Zero)
                throw new InvalidDataException($"El audio «{Path.GetFileName(source)}» no tiene duración legible.");

            string baseName = Path.GetFileNameWithoutExtension(photo.FileName) + "_" +
                started.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string extension = Path.GetExtension(source);
            string target = UniquePath(_session.AudioDir, baseName, extension);

            long created = new DateTimeOffset(started).ToUnixTimeSeconds();
            long id = _session.Db.Catalog.InsertNewRecording(new Recording(0, photoId,
                Path.GetFileName(target), (int)Math.Round(duration.TotalMilliseconds), created));
            try
            {
                File.Move(source, target);
            }
            catch
            {
                // Sin fichero no hay nota: no dejar una fila que apunte a un audio inexistente.
                _session.Db.Catalog.DeleteRecordingRow(id);
                throw;
            }
            recording = _session.Db.Catalog.GetRecording(id)!;

            _session.Db.Undo.Push("Asignar audio a una foto",
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.DeleteRecordingRow(recording.Id);
                    RestoreFromTrash(target, source);
                    RaiseChanged(recording.PhotoId);
                },
                () =>
                {
                    File.Move(source, target);
                    try
                    {
                        lock (CatalogGate.Lock)
                            _session.Db.Catalog.InsertRecordingRow(recording);
                    }
                    catch
                    {
                        RestoreFromTrash(target, source);
                        throw;
                    }
                    RaiseChanged(recording.PhotoId);
                });
        }
        RaiseChanged(recording.PhotoId);
        return recording.Id;
    }

    /// <summary>
    /// Borra un audio sin fila: lo mueve a la papelera de audio. Solo vale para ficheros de
    /// `audio\` que de verdad no tengan nota. No se deshace: queda en la papelera.
    /// </summary>
    public void DeleteOrphan(string absolutePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        string source = Path.GetFullPath(absolutePath);
        if (!IsUnder(source, _session.AudioDir))
            throw new InvalidOperationException(
                $"El fichero «{Path.GetFileName(source)}» no está en _argos\\audio.");
        if (!File.Exists(source))
            throw new FileNotFoundException(
                $"No se encuentra el audio «{Path.GetFileName(source)}»; puede que se haya movido o borrado.", source);

        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            string relative = Path.GetRelativePath(_session.AudioDir, source).Replace('\\', '/');
            bool hasRow = _session.Db.Catalog.GetAllRecordings().Any(recording =>
                string.Equals(recording.FileName.Replace('\\', '/'), relative, StringComparison.OrdinalIgnoreCase));
            if (hasRow)
                throw new InvalidOperationException(
                    $"El fichero «{Path.GetFileName(source)}» ya tiene una nota asignada; bórrala desde la lista de notas.");

            MoveToTrash(source);
        }

        RaiseChanged();
    }

    /// <summary>Quita de la lista una nota cuyo fichero ya no existe. Deshacible.</summary>
    public void ForgetMissing(long recordingId)
    {
        long photoId;
        lock (CatalogGate.Lock)
        {
            EnsureWritable();
            Recording recording = _session.Db.Catalog.GetRecording(recordingId)
                ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
            string path = Path.Combine(_session.AudioDir, recording.FileName);
            if (File.Exists(path))
                throw new InvalidOperationException(
                    $"El fichero de la nota «{recording.FileName}» sí existe; no hay nada que quitar.");
            photoId = recording.PhotoId;
            IReadOnlyList<TranscriptSegment> segments = _session.Db.Catalog.GetTranscriptSegments(recordingId);

            _session.Db.Catalog.DeleteRecordingRow(recordingId);
            _session.Db.Undo.Push("Quitar nota de la lista",
                () =>
                {
                    lock (CatalogGate.Lock)
                    {
                        _session.Db.Catalog.InsertRecordingRow(recording);
                        _session.Db.Catalog.ReplaceTranscriptSegments(recording.Id, segments);
                    }
                    RaiseChanged(recording.PhotoId);
                },
                () =>
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.DeleteRecordingRow(recordingId);
                    RaiseChanged(recording.PhotoId);
                });
        }
        RaiseChanged(photoId);
    }

    /// <summary>Copia una nota a otra carpeta con un nombre legible. Nunca sobrescribe.</summary>
    public string ExportNote(long recordingId, string targetDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDir);

        Recording recording;
        Photo? photo;
        int position;
        lock (CatalogGate.Lock)
        {
            recording = RequireRecording(recordingId);
            photo = _session.Db.Catalog.GetPhoto(recording.PhotoId);
            IReadOnlyList<Recording> siblings = _session.Db.Catalog.GetRecordings(recording.PhotoId)
                .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id).ToArray();
            position = 0;
            for (int index = 0; index < siblings.Count; index++)
            {
                if (siblings[index].Id == recording.Id)
                {
                    position = index + 1;
                    break;
                }
            }
        }

        string source = Path.Combine(_session.AudioDir, recording.FileName);
        string photoBase = photo is null ? "foto-" + recording.PhotoId : Path.GetFileNameWithoutExtension(photo.FileName);
        string stamp = DateTimeOffset.FromUnixTimeSeconds(recording.CreatedUtc).LocalDateTime
            .ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        string name = $"{photoBase} - nota {position} - {stamp}{Path.GetExtension(recording.FileName)}";

        Directory.CreateDirectory(targetDir);
        string destination = UniqueDestination(Path.Combine(targetDir, name));
        File.Copy(source, destination);
        return destination;
    }

    /// <summary>
    /// Exporta un grupo de notas: MP3 numerados, una foto por nota distinta e `indice.csv`.
    /// Nunca escribe en la colección. El progreso va de 0 a 1.
    /// </summary>
    public string ExportGroup(IReadOnlyList<long> recordingIds, string targetDir, string groupName,
        Func<long, string, Task> exportPhotoJpeg, IProgress<double>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(recordingIds);
        ArgumentNullException.ThrowIfNull(exportPhotoJpeg);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDir);

        if (recordingIds.Count == 0)
            throw new ArgumentException("No hay notas que exportar.", nameof(recordingIds));

        var notes = new List<(Recording Recording, string PhotoRelPath, string FolderRelPath)>(recordingIds.Count);
        lock (CatalogGate.Lock)
        {
            IReadOnlyDictionary<long, (Recording Recording, string PhotoRelPath, string FolderRelPath)> rows =
                _session.Db.Catalog.GetRecordingRows()
                    .ToDictionary(row => row.Recording.Id, row => (row.Recording, row.PhotoRelPath, row.FolderRelPath));
            foreach (long id in recordingIds)
            {
                if (!rows.TryGetValue(id, out (Recording Recording, string PhotoRelPath, string FolderRelPath) row))
                    throw new InvalidOperationException($"No existe la nota {id}.");
                RequireFile(row.Recording);
                notes.Add(row);
            }
        }

        Directory.CreateDirectory(targetDir);
        string directory = UniqueDirectory(Path.Combine(targetDir, SanitizeName(groupName)));
        Directory.CreateDirectory(directory);

        var exportedPhotos = new HashSet<long>();
        var csv = new StringBuilder();
        csv.AppendLine(CsvHeader);
        for (int index = 0; index < notes.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            (Recording recording, string photoRelPath, string folderRelPath) = notes[index];
            int number = index + 1;
            string prefix = number.ToString("00", CultureInfo.InvariantCulture);
            string photoBase = string.IsNullOrEmpty(photoRelPath)
                ? "foto-" + recording.PhotoId
                : Path.GetFileNameWithoutExtension(photoRelPath);
            string stamp = DateTimeOffset.FromUnixTimeSeconds(recording.CreatedUtc).LocalDateTime
                .ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
            string extension = Path.GetExtension(recording.FileName);
            string audioName = $"{prefix} - {photoBase} - {stamp}{extension}";
            File.Copy(Path.Combine(_session.AudioDir, recording.FileName), Path.Combine(directory, audioName));

            if (exportedPhotos.Add(recording.PhotoId))
            {
                string jpegName = $"{prefix} - {photoBase}.jpg";
                exportPhotoJpeg(recording.PhotoId, Path.Combine(directory, jpegName)).GetAwaiter().GetResult();
            }

            csv.AppendLine(string.Join(';',
                Escape(prefix),
                Escape(audioName),
                Escape(photoBase),
                Escape(folderRelPath),
                Escape(DateTimeOffset.FromUnixTimeSeconds(recording.CreatedUtc).LocalDateTime
                    .ToString(StampFormat, CultureInfo.InvariantCulture)),
                Escape(FormatDuration(recording.DurationMs)),
                Escape(recording.Title ?? string.Empty),
                Escape(OneLine(recording.TranscriptText))));
            progress?.Report((index + 1) / (double)notes.Count);
        }

        File.WriteAllText(Path.Combine(directory, "indice.csv"), csv.ToString(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return directory;
    }

    private IReadOnlyList<AudioNote> BuildNotes(
        IReadOnlyList<(Recording Recording, string PhotoRelPath, string FolderRelPath)> rows)
    {
        Recording[] ordered = rows.Select(row => row.Recording).ToArray();
        IReadOnlyDictionary<long, long> derived = AudioNoteSessions.Derive(ordered, AudioNoteSessions.DefaultGap);
        var notes = new List<AudioNote>(rows.Count);
        foreach ((Recording recording, string photoRelPath, string folderRelPath) in rows)
        {
            string absolute = Path.Combine(_session.AudioDir, recording.FileName);
            notes.Add(new AudioNote(recording, absolute, photoRelPath, folderRelPath,
                recording.SessionId ?? derived[recording.Id], File.Exists(absolute)));
        }
        return notes;
    }

    private void AddOrphans(string directory, bool inSinFoto, IReadOnlySet<string> known,
        ICollection<OrphanAudioFile> orphans)
    {
        if (!Directory.Exists(directory))
            return;

        foreach (string path in Directory.EnumerateFiles(directory))
        {
            if (!IsAudioFile(path))
                continue;
            string name = Path.GetFileName(path);
            if (!inSinFoto && known.Contains(name))
                continue;

            orphans.Add(new OrphanAudioFile(path,
                Path.GetRelativePath(_session.RootPath, path).Replace('\\', '/'),
                ReadDurationOrZero(path),
                StartOfAudio(path),
                inSinFoto));
        }
    }

    private SplitState CommitSplit(Recording original, string originalPath, SplitOutput output,
        IReadOnlyList<TranscriptSegment> segments, TimeSpan at)
    {
        int cutMs = (int)Math.Round(at.TotalMilliseconds);
        var firstSegments = new List<TranscriptSegment>();
        var secondSegments = new List<TranscriptSegment>();
        foreach (TranscriptSegment segment in segments)
        {
            if (segment.StartMs < cutMs)
                firstSegments.Add(segment with { EndMs = Math.Min(segment.EndMs, cutMs) });
            else
                secondSegments.Add(new TranscriptSegment(segment.StartMs - cutMs, segment.EndMs - cutMs, segment.Text));
        }

        bool divideTranscript = segments.Count > 0;
        TranscriptState state = divideTranscript ? original.TranscriptState : TranscriptState.Pending;
        string? firstText = divideTranscript ? JoinText(firstSegments) : null;
        string? secondText = divideTranscript ? JoinText(secondSegments) : null;
        string? secondTitle = original.Title is null ? null : original.Title + " (2)";
        long secondCreated = original.CreatedUtc +
            (long)Math.Round(at.TotalSeconds, MidpointRounding.AwayFromZero);

        string trash = MoveToTrash(originalPath);
        long firstId = 0;
        long secondId = 0;
        try
        {
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(original.Id);
                firstId = _session.Db.Catalog.InsertNewRecording(new Recording(0, original.PhotoId,
                    Path.GetFileName(output.FirstPath), output.FirstDurationMs, original.CreatedUtc,
                    original.Title, original.SessionId, original.ListenedUtc, state, firstText,
                    original.TranscriptModel, original.TranscriptError));
                secondId = _session.Db.Catalog.InsertNewRecording(new Recording(0, original.PhotoId,
                    Path.GetFileName(output.SecondPath), output.SecondDurationMs, secondCreated,
                    secondTitle, original.SessionId, null, state, secondText,
                    original.TranscriptModel, original.TranscriptError));
                _session.Db.Catalog.ReplaceTranscriptSegments(firstId, firstSegments);
                _session.Db.Catalog.ReplaceTranscriptSegments(secondId, secondSegments);
            });
        }
        catch
        {
            RestoreFromTrash(trash, originalPath);
            throw;
        }

        Recording first = _session.Db.Catalog.GetRecording(firstId)!;
        Recording second = _session.Db.Catalog.GetRecording(secondId)!;

        var stateRecord = new SplitState(original, originalPath, trash, output.FirstPath, output.SecondPath,
            first, second, firstSegments, secondSegments, segments);
        _session.Db.Undo.Push("Partir nota",
            () =>
            {
                lock (CatalogGate.Lock)
                    UndoSplit(stateRecord);
                RaiseChanged(original.PhotoId);
            },
            () =>
            {
                lock (CatalogGate.Lock)
                    RedoSplit(stateRecord);
                RaiseChanged(original.PhotoId);
            });
        return stateRecord;
    }

    private void UndoSplit(SplitState state)
    {
        try
        {
            state.FirstTrash = MoveToTrash(state.FirstPath);
            state.SecondTrash = MoveToTrash(state.SecondPath);
            RestoreFromTrash(state.OriginalTrash, state.OriginalPath);
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(state.First.Id);
                _session.Db.Catalog.DeleteRecordingRow(state.Second.Id);
                _session.Db.Catalog.InsertRecordingRow(state.Original);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.Original.Id, state.OriginalSegments);
            });
        }
        catch
        {
            if (!File.Exists(state.FirstPath))
                RestoreFromTrash(state.FirstTrash!, state.FirstPath);
            if (!File.Exists(state.SecondPath))
                RestoreFromTrash(state.SecondTrash!, state.SecondPath);
            if (File.Exists(state.OriginalPath))
                state.OriginalTrash = MoveToTrash(state.OriginalPath);
            throw;
        }
    }

    private void RedoSplit(SplitState state)
    {
        try
        {
            state.OriginalTrash = MoveToTrash(state.OriginalPath);
            RestoreFromTrash(state.FirstTrash!, state.FirstPath);
            RestoreFromTrash(state.SecondTrash!, state.SecondPath);
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(state.Original.Id);
                _session.Db.Catalog.InsertRecordingRow(state.First);
                _session.Db.Catalog.InsertRecordingRow(state.Second);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.First.Id, state.FirstSegments);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.Second.Id, state.SecondSegments);
            });
        }
        catch
        {
            if (!File.Exists(state.OriginalPath) && !string.IsNullOrEmpty(state.OriginalTrash))
                RestoreFromTrash(state.OriginalTrash, state.OriginalPath);
            if (File.Exists(state.FirstPath))
                state.FirstTrash = MoveToTrash(state.FirstPath);
            if (File.Exists(state.SecondPath))
                state.SecondTrash = MoveToTrash(state.SecondPath);
            throw;
        }
    }

    private MergeState CommitMerge(Recording first, Recording second, string firstPath, string secondPath,
        MergeOutput output, IReadOnlyList<TranscriptSegment> firstSegments, IReadOnlyList<TranscriptSegment> secondSegments)
    {
        Recording currentFirst = RequireRecording(first.Id);
        Recording currentSecond = RequireRecording(second.Id);
        if (currentFirst.FileName != first.FileName || currentSecond.FileName != second.FileName)
            throw new InvalidOperationException("Las notas cambiaron mientras se unían; vuelve a intentarlo.");

        var merged = new List<TranscriptSegment>(firstSegments.Count + secondSegments.Count);
        merged.AddRange(firstSegments);
        foreach (TranscriptSegment segment in secondSegments)
        {
            merged.Add(new TranscriptSegment(segment.StartMs + first.DurationMs,
                segment.EndMs + first.DurationMs, segment.Text));
        }

        bool complete = first.TranscriptState == TranscriptState.Done && second.TranscriptState == TranscriptState.Done;
        bool noSpeech = first.TranscriptState == TranscriptState.NoSpeech
            && second.TranscriptState == TranscriptState.NoSpeech;
        TranscriptState state = merged.Count == 0
            ? noSpeech ? TranscriptState.NoSpeech : TranscriptState.Pending
            : complete ? TranscriptState.Done : first.TranscriptState;

        string firstTrash = MoveToTrash(firstPath);
        string secondTrash;
        try
        {
            secondTrash = MoveToTrash(secondPath);
        }
        catch
        {
            RestoreFromTrash(firstTrash, firstPath);
            throw;
        }

        long newId = 0;
        try
        {
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(first.Id);
                _session.Db.Catalog.DeleteRecordingRow(second.Id);
                newId = _session.Db.Catalog.InsertNewRecording(new Recording(0, first.PhotoId,
                    Path.GetFileName(output.OutputPath), output.DurationMs, first.CreatedUtc,
                    first.Title, first.SessionId, first.ListenedUtc, state, JoinText(merged),
                    first.TranscriptModel, first.TranscriptError));
                _session.Db.Catalog.ReplaceTranscriptSegments(newId, merged);
            });
        }
        catch
        {
            RestoreFromTrash(firstTrash, firstPath);
            RestoreFromTrash(secondTrash, secondPath);
            throw;
        }
        Recording created = _session.Db.Catalog.GetRecording(newId)!;

        var record = new MergeState(first, second, firstPath, secondPath, firstTrash, secondTrash,
            output.OutputPath, created, firstSegments, secondSegments, merged);
        _session.Db.Undo.Push("Unir notas",
            () =>
            {
                lock (CatalogGate.Lock)
                    UndoMerge(record);
                RaiseChanged(first.PhotoId);
            },
            () =>
            {
                lock (CatalogGate.Lock)
                    RedoMerge(record);
                RaiseChanged(first.PhotoId);
            });
        return record;
    }

    private void UndoMerge(MergeState state)
    {
        state.OutputTrash = MoveToTrash(state.OutputPath);
        RestoreFromTrash(state.FirstTrash, state.FirstPath);
        RestoreFromTrash(state.SecondTrash, state.SecondPath);
        try
        {
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(state.New.Id);
                _session.Db.Catalog.InsertRecordingRow(state.First);
                _session.Db.Catalog.InsertRecordingRow(state.Second);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.First.Id, state.FirstSegments);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.Second.Id, state.SecondSegments);
            });
        }
        catch
        {
            if (!File.Exists(state.OutputPath))
                RestoreFromTrash(state.OutputTrash, state.OutputPath);
            if (File.Exists(state.FirstPath))
                state.FirstTrash = MoveToTrash(state.FirstPath);
            if (File.Exists(state.SecondPath))
                state.SecondTrash = MoveToTrash(state.SecondPath);
            throw;
        }
    }

    private void RedoMerge(MergeState state)
    {
        state.FirstTrash = MoveToTrash(state.FirstPath);
        state.SecondTrash = MoveToTrash(state.SecondPath);
        RestoreFromTrash(state.OutputTrash!, state.OutputPath);
        try
        {
            _session.Db.Catalog.RunInTransaction(() =>
            {
                _session.Db.Catalog.DeleteRecordingRow(state.First.Id);
                _session.Db.Catalog.DeleteRecordingRow(state.Second.Id);
                _session.Db.Catalog.InsertRecordingRow(state.New);
                _session.Db.Catalog.ReplaceTranscriptSegments(state.New.Id, state.MergedSegments);
            });
        }
        catch
        {
            if (!File.Exists(state.FirstPath))
                RestoreFromTrash(state.FirstTrash, state.FirstPath);
            if (!File.Exists(state.SecondPath))
                RestoreFromTrash(state.SecondTrash, state.SecondPath);
            if (File.Exists(state.OutputPath))
                state.OutputTrash = MoveToTrash(state.OutputPath);
            throw;
        }
    }

    private SplitOutput ProduceSplit(string originalPath, TimeSpan at)
    {
        string baseName = Path.GetFileNameWithoutExtension(originalPath);
        string firstPath = UniquePath(_session.AudioDir, baseName + "_a", ".mp3");
        string secondPath = UniquePath(_session.AudioDir, baseName + "_b", ".mp3");
        long firstMs;
        long secondMs;

        try
        {
            if (string.Equals(Path.GetExtension(originalPath), ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                Mp3FileInfo info = Mp3Frames.Read(originalPath);
                if (info.Frames.Count < 2)
                    throw new InvalidDataException(
                        $"El MP3 «{Path.GetFileName(originalPath)}» es demasiado corto para partirlo.");

                long frameMs = info.SamplesPerFrame * 1000 / info.SampleRate;
                int boundary = (int)Math.Round(at.TotalMilliseconds / (double)frameMs);
                boundary = Math.Clamp(boundary, 1, info.Frames.Count - 1);

                Mp3Frames.WriteFrameRange(originalPath, info, 0, boundary, firstPath);
                Mp3Frames.WriteFrameRange(originalPath, info, boundary, info.Frames.Count - boundary, secondPath);
                firstMs = (long)Math.Round(boundary * (double)info.SamplesPerFrame / info.SampleRate * 1000);
                secondMs = info.DurationMs - firstMs;
            }
            else
            {
                string temp = DecodeToWav(originalPath);
                try
                {
                    WavPcmFile wav = WavPcmFile.OpenAndRepair(temp);
                    long cutByte = (long)(at.TotalSeconds * wav.ByteRate);
                    cutByte -= cutByte % Math.Max(1, wav.Format.Channels * (wav.Format.BitsPerSample / 8));
                    if (cutByte <= 0 || cutByte >= wav.DataLength)
                        throw new InvalidDataException("El corte queda fuera del audio.");

                    _encoder.Encode(temp, wav.DataOffset, cutByte, wav.Format, firstPath);
                    _encoder.Encode(temp, wav.DataOffset + cutByte, wav.DataLength - cutByte, wav.Format, secondPath);
                    firstMs = (long)Math.Round(cutByte * 1000.0 / wav.ByteRate);
                    secondMs = wav.DurationMs - firstMs;
                }
                finally
                {
                    DeleteQuietly(temp);
                }
            }
        }
        catch
        {
            DeleteQuietly(firstPath);
            DeleteQuietly(secondPath);
            throw;
        }

        return new SplitOutput(firstPath, secondPath, (int)Math.Max(0, firstMs), (int)Math.Max(0, secondMs));
    }

    private MergeOutput ProduceMerge(Recording first, Recording second, string firstPath, string secondPath)
    {
        string baseName = Path.GetFileNameWithoutExtension(firstPath);
        string outputPath = UniquePath(_session.AudioDir, baseName + "_unida", ".mp3");

        try
        {
            if (IsMp3(firstPath) && IsMp3(secondPath))
            {
                Mp3FileInfo firstInfo = Mp3Frames.Read(firstPath);
                Mp3FileInfo secondInfo = Mp3Frames.Read(secondPath);
                if (firstInfo.SampleRate == secondInfo.SampleRate && firstInfo.Channels == secondInfo.Channels)
                {
                    Mp3Frames.Concatenate(outputPath, (firstPath, firstInfo), (secondPath, secondInfo));
                    int duration = (int)Math.Min(int.MaxValue, (long)first.DurationMs + second.DurationMs);
                    return new MergeOutput(outputPath, duration);
                }
            }

            string temp = DecodeConcatenatedToWav(firstPath, secondPath);
            try
            {
                WavPcmFile wav = WavPcmFile.OpenAndRepair(temp);
                _encoder.Encode(temp, wav.DataOffset, wav.DataLength, wav.Format, outputPath);
                return new MergeOutput(outputPath,
                    (int)Math.Min(int.MaxValue, (long)first.DurationMs + second.DurationMs));
            }
            finally
            {
                DeleteQuietly(temp);
            }
        }
        catch
        {
            DeleteQuietly(outputPath);
            throw;
        }
    }

    private Recording? NextRecording(Recording recording)
    {
        IReadOnlyList<Recording> siblings = _session.Db.Catalog.GetAllRecordings()
            .Where(candidate => candidate.PhotoId == recording.PhotoId)
            .ToArray();
        for (int index = 0; index < siblings.Count; index++)
        {
            if (siblings[index].Id == recording.Id)
                return index + 1 < siblings.Count ? siblings[index + 1] : null;
        }
        return null;
    }

    private static string DecodeToWav(string sourcePath)
    {
        MediaFoundationApi.Startup();
        string temp = Path.Combine(Path.GetTempPath(), "argos-audio-" + Guid.NewGuid().ToString("N") + ".wav");
        using var reader = new MediaFoundationReader(sourcePath);
        WaveFileWriter.CreateWaveFile16(temp, reader.ToSampleProvider());
        return temp;
    }

    private static string DecodeConcatenatedToWav(string firstPath, string secondPath)
    {
        MediaFoundationApi.Startup();
        string temp = Path.Combine(Path.GetTempPath(), "argos-audio-" + Guid.NewGuid().ToString("N") + ".wav");
        using var first = new MediaFoundationReader(firstPath);
        int sampleRate = first.WaveFormat.SampleRate;
        var format = new WaveFormat(sampleRate, 16, 1);
        using (var writer = new WaveFileWriter(temp, format))
        {
            AppendMono(first, writer);
            using var second = new MediaFoundationReader(secondPath);
            AppendMono(second, writer);
        }
        return temp;
    }

    private static void AppendMono(MediaFoundationReader reader, WaveFileWriter writer)
    {
        using var resampler = new MediaFoundationResampler(reader, writer.WaveFormat);
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
            writer.Write(buffer, 0, read);
    }

    private void EnsureWritable()
    {
        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "la colección se abrió en solo lectura");
    }

    private Recording RequireRecording(long recordingId)
    {
        Recording recording = _session.Db.Catalog.GetRecording(recordingId)
            ?? throw new InvalidOperationException($"No existe la nota {recordingId}.");
        RequireFile(recording);
        return recording;
    }

    private void RequireFile(Recording recording)
    {
        string path = Path.Combine(_session.AudioDir, recording.FileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"No se encuentra el audio «{recording.FileName}»; puede que se haya movido o borrado." + MissingFileHint,
                path);
        }
    }

    private string MoveToTrash(string path)
    {
        string trashDir = Path.Combine(_session.AudioDir, TrashFolderName);
        Directory.CreateDirectory(trashDir);
        string target = UniquePath(trashDir, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        File.Move(path, target);
        return target;
    }

    private static void RestoreFromTrash(string trash, string original)
    {
        string? directory = Path.GetDirectoryName(original);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.Move(trash, original);
    }

    /// <summary>
    /// Fecha local de comienzo de un audio: la marca `yyyyMMddHHmmss` que lleve el nombre y,
    /// si no hay, la fecha del fichero.
    /// </summary>
    private static DateTime StartOfAudio(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int bis = name.IndexOf("_bis", StringComparison.OrdinalIgnoreCase);
        if (bis > 0)
            name = name[..bis];

        foreach (string part in name.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            if (DateTime.TryParseExact(part, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime parsed))
            {
                return DateTime.SpecifyKind(parsed, DateTimeKind.Local);
            }
        }

        return File.GetLastWriteTime(path);
    }

    /// <summary>Regenera la onda de un audio nuevo; si falla, el cambio de la nota ya está hecho.</summary>
    private void TryGeneratePeaks(string path)
    {
        try
        {
            WaveformPeaks.GetOrCompute(_session.AudioDir, path, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo calcular la onda de «{path}»: {ex.Message}");
        }
    }

    private static TimeSpan ReadDuration(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"No se encuentra el audio «{Path.GetFileName(path)}».", path);

        if (IsMp3(path))
        {
            using var reader = new Mp3FileReader(path);
            return reader.TotalTime;
        }

        MediaFoundationApi.Startup();
        using var media = new MediaFoundationReader(path);
        return media.TotalTime;
    }

    private static TimeSpan ReadDurationOrZero(string path)
    {
        try
        {
            return ReadDuration(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or COMException)
        {
            Trace.TraceWarning($"No puedo leer la duración de «{path}»: {ex.Message}");
            return TimeSpan.Zero;
        }
    }

    private static bool IsMp3(string path)
        => string.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);

    private static bool IsAudioFile(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wav", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnder(string candidate, string directory)
    {
        string root = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(candidate).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static string UniquePath(string directory, string baseName, string extension)
    {
        string first = Path.Combine(directory, baseName + extension);
        if (!File.Exists(first) && !Directory.Exists(first))
            return first;

        string bis = Path.Combine(directory, baseName + "_bis" + extension);
        if (!File.Exists(bis) && !Directory.Exists(bis))
            return bis;

        for (int number = 2; ; number++)
        {
            string candidate = Path.Combine(directory,
                baseName + "_bis" + number.ToString(CultureInfo.InvariantCulture) + extension);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
    }

    private static string UniqueDestination(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return path;

        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int number = 2; ; number++)
        {
            string candidate = Path.Combine(directory,
                name + " (" + number.ToString(CultureInfo.InvariantCulture) + ")" + extension);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }
    }

    private static string UniqueDirectory(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
            return path;

        for (int number = 2; ; number++)
        {
            string candidate = path + " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
                return candidate;
        }
    }

    private static string SanitizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Notas de audio";

        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
        var builder = new StringBuilder(name.Length);
        foreach (char character in name.Trim())
            builder.Append(invalid.Contains(character) ? '_' : character);
        string cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? "Notas de audio" : cleaned;
    }

    private static string FormatDuration(int durationMs)
        => TimeSpan.FromMilliseconds(durationMs).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    private static string OneLine(string? text)
        => text is null ? string.Empty : text.Replace("\r", " ").Replace("\n", " ").Trim();

    private static string Escape(string value)
    {
        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private static string? JoinText(IReadOnlyList<TranscriptSegment> segments)
    {
        if (segments.Count == 0)
            return null;
        return string.Join(' ', segments.Select(segment => segment.Text).Where(text => text.Length > 0));
    }

    private static void DeleteQuietly(string path)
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

    /// <summary>
    /// Avisa de notas creadas fuera de esta clase (el troceado de la entrevista escribe directamente
    /// en el catálogo): reproductores y listas de esas fotos se refrescan (tarea 158).
    /// </summary>
    public void NotifyAdded(IReadOnlyCollection<long> photoIds)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        if (photoIds.Count > 0)
            RaiseChanged(photoIds.ToArray());
    }

    private void RaiseChanged(params long[] photoIds)
        => Changed?.Invoke(this, new AudioNotesChangedEventArgs(photoIds.Distinct().ToArray()));

    private sealed record SplitOutput(string FirstPath, string SecondPath, int FirstDurationMs, int SecondDurationMs);

    private sealed record MergeOutput(string OutputPath, int DurationMs);

    private sealed class SplitState
    {
        public SplitState(Recording original, string originalPath, string originalTrash,
            string firstPath, string secondPath, Recording first, Recording second,
            IReadOnlyList<TranscriptSegment> firstSegments, IReadOnlyList<TranscriptSegment> secondSegments,
            IReadOnlyList<TranscriptSegment> originalSegments)
        {
            Original = original;
            OriginalPath = originalPath;
            OriginalTrash = originalTrash;
            FirstPath = firstPath;
            SecondPath = secondPath;
            First = first;
            Second = second;
            FirstSegments = firstSegments;
            SecondSegments = secondSegments;
            OriginalSegments = originalSegments;
        }

        public Recording Original { get; }
        public string OriginalPath { get; }
        public string OriginalTrash { get; set; }
        public string FirstPath { get; }
        public string SecondPath { get; }
        public string? FirstTrash { get; set; }
        public string? SecondTrash { get; set; }
        public Recording First { get; }
        public Recording Second { get; }
        public IReadOnlyList<TranscriptSegment> FirstSegments { get; }
        public IReadOnlyList<TranscriptSegment> SecondSegments { get; }
        public IReadOnlyList<TranscriptSegment> OriginalSegments { get; }
    }

    private sealed class MergeState
    {
        public MergeState(Recording first, Recording second, string firstPath, string secondPath,
            string firstTrash, string secondTrash, string outputPath, Recording created,
            IReadOnlyList<TranscriptSegment> firstSegments, IReadOnlyList<TranscriptSegment> secondSegments,
            IReadOnlyList<TranscriptSegment> mergedSegments)
        {
            First = first;
            Second = second;
            FirstPath = firstPath;
            SecondPath = secondPath;
            FirstTrash = firstTrash;
            SecondTrash = secondTrash;
            OutputPath = outputPath;
            New = created;
            FirstSegments = firstSegments;
            SecondSegments = secondSegments;
            MergedSegments = mergedSegments;
        }

        public Recording First { get; }
        public Recording Second { get; }
        public string FirstPath { get; }
        public string SecondPath { get; }
        public string FirstTrash { get; set; }
        public string SecondTrash { get; set; }
        public string OutputPath { get; }
        public string? OutputTrash { get; set; }
        public Recording New { get; }
        public IReadOnlyList<TranscriptSegment> FirstSegments { get; }
        public IReadOnlyList<TranscriptSegment> SecondSegments { get; }
        public IReadOnlyList<TranscriptSegment> MergedSegments { get; }
    }
}
