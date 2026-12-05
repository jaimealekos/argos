using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Tests.Storage;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: datos y operaciones de Core sobre las notas de audio.</summary>
public class AudioNotesTests
{
    [Fact]
    public void SetTitleIsUndoableAndNotifiesThePhoto()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 100);
        var notes = new AudioNotes(session);
        var changed = new List<IReadOnlyList<long>>();
        notes.Changed += (_, e) => changed.Add(e.PhotoIds);

        notes.SetTitle(id, "  La boda de los tíos  ");

        Assert.Equal("La boda de los tíos", session.Db.Catalog.GetRecording(id)!.Title);
        Assert.Equal(new long[] { photoId }, changed[^1]);

        session.Db.Undo.Undo();
        Assert.Null(session.Db.Catalog.GetRecording(id)!.Title);
        Assert.Equal(new long[] { photoId }, changed[^1]);

        session.Db.Undo.Redo();
        Assert.Equal("La boda de los tíos", session.Db.Catalog.GetRecording(id)!.Title);
    }

    [Fact]
    public void MarkListenedSetsTheTimeOnlyOnceAndIsNotUndoable()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 100);
        var notes = new AudioNotes(session);

        notes.MarkListened(id);
        long? first = session.Db.Catalog.GetRecording(id)!.ListenedUtc;
        Assert.NotNull(first);
        Assert.Equal("Añadir grabación", session.Db.Undo.UndoDescription);

        notes.MarkListened(id);
        Assert.Equal(first, session.Db.Catalog.GetRecording(id)!.ListenedUtc);
    }

    [Fact]
    public void MoveToPhotoIsUndoableAndNotifiesBothPhotos()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long first = InsertPhoto(session, "A/uno.jpg");
        long second = InsertPhoto(session, "A/dos.jpg");
        long id = AddNote(session, first, "voz.mp3", 1000, createdUtc: 100);
        var notes = new AudioNotes(session);
        var changed = new List<IReadOnlyList<long>>();
        notes.Changed += (_, e) => changed.Add(e.PhotoIds);

        notes.MoveToPhoto(id, second);

        Assert.Equal(second, session.Db.Catalog.GetRecording(id)!.PhotoId);
        Assert.Equal(new[] { first, second }, changed[^1].OrderBy(value => value).ToArray());

        session.Db.Undo.Undo();
        Assert.Equal(first, session.Db.Catalog.GetRecording(id)!.PhotoId);
    }

    [Fact]
    public void SplitTenSecondMp3IntoTenAndSixSecondsKeepsTheTranscriptAndSession()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        string fileName = "foto_20261119120000.mp3";
        WriteTone(Path.Combine(session.AudioDir, fileName), 10);
        long id = session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, fileName, 10_000, 1_000,
            Title: "nota", SessionId: 77, TranscriptState: TranscriptState.Done, TranscriptText: "uno dos tres",
            TranscriptModel: "whisper", TranscriptError: "previo"));
        session.Db.Catalog.ReplaceTranscriptSegments(id, new[]
        {
            new TranscriptSegment(0, 2000, "uno"),
            new TranscriptSegment(3000, 4500, "dos"),
            new TranscriptSegment(5000, 7000, "tres"),
        });
        var notes = new AudioNotes(session);

        (long first, long second) = notes.Split(id, TimeSpan.FromSeconds(4));

        Assert.Equal(2, session.Db.Catalog.GetRecordings(photoId).Count);
        Recording firstRow = session.Db.Catalog.GetRecording(first)!;
        Recording secondRow = session.Db.Catalog.GetRecording(second)!;
        Assert.Equal(TranscriptState.Done, firstRow.TranscriptState);
        Assert.Equal("whisper", firstRow.TranscriptModel);
        Assert.Equal("previo", secondRow.TranscriptError);
        Assert.Equal("nota", firstRow.Title);
        Assert.Equal("nota (2)", secondRow.Title);
        Assert.Equal(77, firstRow.SessionId);
        Assert.Equal(77, secondRow.SessionId);
        Assert.Equal(1_004, secondRow.CreatedUtc);
        Assert.InRange(DurationSeconds(Path.Combine(session.AudioDir, firstRow.FileName)), 3.95, 4.05);
        Assert.InRange(DurationSeconds(Path.Combine(session.AudioDir, secondRow.FileName)), 5.95, 6.05);

        IReadOnlyList<TranscriptSegment> firstSegments = session.Db.Catalog.GetTranscriptSegments(first);
        IReadOnlyList<TranscriptSegment> secondSegments = session.Db.Catalog.GetTranscriptSegments(second);
        Assert.Equal(new[] { 0, 3000 }, firstSegments.Select(segment => segment.StartMs).ToArray());
        Assert.Equal(4000, firstSegments[^1].EndMs);
        Assert.Equal(1000, Assert.Single(secondSegments).StartMs);
        Assert.Equal("uno dos", firstRow.TranscriptText);
        Assert.Equal("tres", secondRow.TranscriptText);

        session.Db.Undo.Undo();

        Recording restored = Assert.Single(session.Db.Catalog.GetRecordings(photoId));
        Assert.Equal(fileName, restored.FileName);
        Assert.Equal("nota", restored.Title);
        Assert.Equal(3, session.Db.Catalog.GetTranscriptSegments(restored.Id).Count);
        Assert.True(File.Exists(Path.Combine(session.AudioDir, fileName)));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*_a.mp3"));
        Assert.Empty(Directory.GetFiles(session.AudioDir, "*_b.mp3"));
    }

    [Fact]
    public void SplitRejectsCutsNearTheEnds()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 10_000, createdUtc: 100);
        var notes = new AudioNotes(session);

        Assert.Throws<ArgumentOutOfRangeException>(() => notes.Split(id, TimeSpan.FromSeconds(0.5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => notes.Split(id, TimeSpan.FromSeconds(9.5)));
    }

    [Fact]
    public void MergeMp3KeepsTheFrameBytesAndUndoRestoresBoth()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long first = AddNote(session, photoId, "uno.mp3", 2000, createdUtc: 1_000);
        long second = AddNote(session, photoId, "dos.mp3", 1000, createdUtc: 1_003);
        string firstPath = Path.Combine(session.AudioDir, "uno.mp3");
        string secondPath = Path.Combine(session.AudioDir, "dos.mp3");
        byte[] expected = FrameBytes(firstPath).Concat(FrameBytes(secondPath)).ToArray();
        var notes = new AudioNotes(session);

        long merged = notes.MergeWithNext(first);

        Recording row = session.Db.Catalog.GetRecording(merged)!;
        Assert.Single(session.Db.Catalog.GetRecordings(photoId));
        Assert.InRange(row.DurationMs, 2800, 3200);
        Assert.Equal(expected, FrameBytes(Path.Combine(session.AudioDir, row.FileName)));

        session.Db.Undo.Undo();

        Assert.Equal(new[] { "dos.mp3", "uno.mp3" },
            session.Db.Catalog.GetRecordings(photoId).Select(recording => recording.FileName).OrderBy(name => name).ToArray());
        Assert.True(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
    }

    [Fact]
    public void MergeWithWavRecodesToMp3()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        WriteWav(Path.Combine(session.AudioDir, "uno.wav"), 1);
        WriteTone(Path.Combine(session.AudioDir, "dos.mp3"), 1);
        long first = session.Db.Catalog.AddRecording(photoId, "uno.wav", 1000, 1000);
        long second = session.Db.Catalog.AddRecording(photoId, "dos.mp3", 1000, 1010);
        var notes = new AudioNotes(session);

        long merged = notes.MergeWithNext(first);

        Recording row = session.Db.Catalog.GetRecording(merged)!;
        Assert.EndsWith(".mp3", row.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(row.DurationMs, 1700, 2300);
        Assert.True(File.Exists(Path.Combine(session.AudioDir, row.FileName)));
        Assert.Null(session.Db.Catalog.GetRecording(second));
    }

    [Fact]
    public void MergeWithoutANextNoteThrows()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 100);
        var notes = new AudioNotes(session);

        var error = Assert.Throws<InvalidOperationException>(() => notes.MergeWithNext(id));
        Assert.Equal("No hay otra nota después en esta foto.", error.Message);
    }

    [Fact]
    public void AssignOrphanMovesTheFileAndUndoReturnsItToSinFoto()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        string sinFoto = Path.Combine(session.AudioDir, "sin-foto");
        Directory.CreateDirectory(sinFoto);
        string source = Path.Combine(sinFoto, "entrevista_20261119120000.mp3");
        WriteTone(source, 1);
        var notes = new AudioNotes(session);

        long id = notes.AssignOrphan(source, photoId);

        Recording row = session.Db.Catalog.GetRecording(id)!;
        Assert.Equal(photoId, row.PhotoId);
        Assert.Equal("foto_20261119120000.mp3", row.FileName);
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, row.FileName)));
        Assert.Equal(new DateTimeOffset(new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Local)).ToUnixTimeSeconds(),
            row.CreatedUtc);

        session.Db.Undo.Undo();

        Assert.Null(session.Db.Catalog.GetRecording(id));
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(session.AudioDir, row.FileName)));
    }

    [Fact]
    public void AssignOrphanRejectsFilesOutsideSinFoto()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        string path = Path.Combine(session.AudioDir, "suelto.mp3");
        WriteTone(path, 1);
        var notes = new AudioNotes(session);

        Assert.Throws<InvalidOperationException>(() => notes.AssignOrphan(path, photoId));
    }

    [Fact]
    public void ForgetMissingRemovesTheRowAndUndoRestoresIt()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = session.Db.Catalog.AddRecording(photoId, "fantasma.mp3", 1000, 100);
        var notes = new AudioNotes(session);

        notes.ForgetMissing(id);

        Assert.Null(session.Db.Catalog.GetRecording(id));

        session.Db.Undo.Undo();

        Assert.NotNull(session.Db.Catalog.GetRecording(id));
    }

    [Fact]
    public void DeleteMovesTheFileToTrashAndUndoRestoresBoth()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 100);
        string original = Path.Combine(session.AudioDir, "voz.mp3");
        var notes = new AudioNotes(session);

        notes.Delete(id);

        Assert.Null(session.Db.Catalog.GetRecording(id));
        Assert.False(File.Exists(original));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "papelera", "voz.mp3")));

        session.Db.Undo.Undo();

        Assert.NotNull(session.Db.Catalog.GetRecording(id));
        Assert.True(File.Exists(original));
    }

    [Fact]
    public void OrphansListsOnlyFilesWithoutRows()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        AddNote(session, photoId, "con-fila.mp3", 1000, createdUtc: 100);
        WriteTone(Path.Combine(session.AudioDir, "suelta.mp3"), 1);
        string sinFoto = Path.Combine(session.AudioDir, "sin-foto");
        Directory.CreateDirectory(sinFoto);
        WriteTone(Path.Combine(sinFoto, "sin.mp3"), 1);

        string grabando = Path.Combine(session.AudioDir, "grabando");
        string papelera = Path.Combine(session.AudioDir, "papelera");
        string ondas = Path.Combine(session.AudioDir, "ondas");
        Directory.CreateDirectory(grabando);
        Directory.CreateDirectory(papelera);
        Directory.CreateDirectory(ondas);
        WriteTone(Path.Combine(grabando, "g.mp3"), 1);
        WriteTone(Path.Combine(papelera, "p.mp3"), 1);
        WriteTone(Path.Combine(ondas, "o.mp3"), 1);

        IReadOnlyList<OrphanAudioFile> orphans = new AudioNotes(session).Orphans();

        Assert.Equal(new[] { "sin.mp3", "suelta.mp3" },
            orphans.Select(orphan => Path.GetFileName(orphan.AbsolutePath)).ToArray());
        Assert.True(orphans[0].InSinFoto);
        Assert.False(orphans[1].InSinFoto);
        Assert.All(orphans, orphan => Assert.True(orphan.Duration > TimeSpan.Zero));
        Assert.All(orphans, orphan => Assert.StartsWith("_argos/audio/", orphan.RelPath));
    }

    [Fact]
    public void DeleteOrphanMovesTheFileToTheTrashAndNotifies()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        string source = Path.Combine(session.AudioDir, "suelta_20261119120000.mp3");
        WriteTone(source, 1);
        var notes = new AudioNotes(session);
        int changes = 0;
        notes.Changed += (_, _) => changes++;

        notes.DeleteOrphan(source);

        Assert.False(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "papelera", "suelta_20261119120000.mp3")));
        Assert.Empty(notes.Orphans());
        Assert.Equal(1, changes);
    }

    [Fact]
    public void DeleteOrphanRejectsFilesWithARow()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        AddNote(session, photoId, "con-fila.mp3", 1000, createdUtc: 100);
        string path = Path.Combine(session.AudioDir, "con-fila.mp3");
        var notes = new AudioNotes(session);

        var error = Assert.Throws<InvalidOperationException>(() => notes.DeleteOrphan(path));

        Assert.Contains("ya tiene una nota asignada", error.Message);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void DeleteOrphanRejectsFilesOutsideAudioDir()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        string path = Path.Combine(tmp.Root, "fuera.mp3");
        WriteTone(path, 1);
        var notes = new AudioNotes(session);

        var error = Assert.Throws<InvalidOperationException>(() => notes.DeleteOrphan(path));

        Assert.Contains("no está en _argos\\audio", error.Message);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void StatsCountNotesPhotosSessionsUnlistenedAndPending()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long firstPhoto = InsertPhoto(session, "A/uno.jpg");
        long secondPhoto = InsertPhoto(session, "A/dos.jpg");
        session.Db.Catalog.AddRecording(firstPhoto, "a.mp3", 60_000, 1_000);
        session.Db.Catalog.AddRecording(firstPhoto, "b.mp3", 60_000, 1_065);
        long third = session.Db.Catalog.AddRecording(secondPhoto, "c.mp3", 30_000, 10_000);
        var notes = new AudioNotes(session);

        AudioNotesStats stats = notes.Stats();

        Assert.Equal(3, stats.Notes);
        Assert.Equal(2, stats.Photos);
        Assert.Equal(2, stats.Sessions);
        Assert.Equal(3, stats.Unlistened);
        Assert.Equal(3, stats.Pending);
        Assert.InRange(stats.Total.TotalSeconds, 149, 151);

        notes.MarkListened(third);
        Assert.Equal(2, notes.Stats().Unlistened);
    }

    [Fact]
    public void ExportNoteUsesTheVisibleNameAndNeverOverwrites()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 1_000);
        var notes = new AudioNotes(session);
        string target = Path.Combine(tmp.Root, "export");

        string first = notes.ExportNote(id, target);
        string second = notes.ExportNote(id, target);

        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.StartsWith("foto - nota 1 - ", Path.GetFileName(first));
        Assert.Contains(" (2)", Path.GetFileName(second));
    }

    [Fact]
    public void ExportGroupWritesNumberedAudioPhotosAndCsv()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long firstPhoto = InsertPhoto(session, "A/foto1.jpg");
        long secondPhoto = InsertPhoto(session, "A/foto2.jpg");
        long first = AddTitledNote(session, firstPhoto, "uno.mp3", 1_000, 1_000, "La boda", "habla la abuela");
        long second = AddTitledNote(session, firstPhoto, "dos.mp3", 2_000, 1_100, null, null);
        long third = AddTitledNote(session, secondPhoto, "tres.mp3", 3_000, 1_200, "El viaje", "recuerdos");
        var notes = new AudioNotes(session);
        string target = Path.Combine(tmp.Root, "export");
        var exportedPhotos = new List<long>();
        var progress = new ProgressCatcher();

        string directory = notes.ExportGroup(new[] { first, second, third }, target, "Sesión 1",
            (photoId, path) =>
            {
                exportedPhotos.Add(photoId);
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
                return Task.CompletedTask;
            }, progress, CancellationToken.None);

        Assert.True(Directory.Exists(directory));
        Assert.EndsWith("Sesión 1", directory);
        string[] audio = Directory.GetFiles(directory, "*.mp3").OrderBy(path => path).ToArray();
        Assert.Equal(3, audio.Length);
        Assert.StartsWith("01 - foto1 - ", Path.GetFileName(audio[0]));
        Assert.StartsWith("02 - foto1 - ", Path.GetFileName(audio[1]));
        Assert.StartsWith("03 - foto2 - ", Path.GetFileName(audio[2]));
        Assert.Equal(new long[] { firstPhoto, secondPhoto }, exportedPhotos);
        Assert.Equal(2, Directory.GetFiles(directory, "*.jpg").Length);
        Assert.Equal(1.0, progress.Last);

        byte[] csvBytes = File.ReadAllBytes(Path.Combine(directory, "indice.csv"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csvBytes.Take(3).ToArray());
        string csv = File.ReadAllText(Path.Combine(directory, "indice.csv"));
        string[] lines = csv.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith("n;fichero_audio;foto;carpeta;fecha_grabacion;duracion;titulo;transcripcion", lines[0]);
        Assert.Contains("La boda", lines[1]);
        Assert.Contains("habla la abuela", lines[1]);
    }

    [Fact]
    public void ExportGroupRespectsCancellation()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "voz.mp3", 1000, createdUtc: 1_000);
        var notes = new AudioNotes(session);
        string target = Path.Combine(tmp.Root, "export");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => notes.ExportGroup(new[] { id }, target, "Sesión",
            (_, path) => Task.CompletedTask, null, cancellation.Token));
    }

    [Fact]
    public void ForPhotoReturnsOnlyItsNotesInOrder()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long firstPhoto = InsertPhoto(session, "A/uno.jpg");
        long secondPhoto = InsertPhoto(session, "A/dos.jpg");
        long later = AddNote(session, firstPhoto, "b.mp3", 1000, createdUtc: 2_000);
        long other = AddNote(session, secondPhoto, "otra.mp3", 1000, createdUtc: 1_500);
        long earlier = AddNote(session, firstPhoto, "a.mp3", 1000, createdUtc: 1_000);

        IReadOnlyList<AudioNote> notes = new AudioNotes(session).ForPhoto(firstPhoto);

        Assert.Equal(new[] { earlier, later }, notes.Select(note => note.Recording.Id).ToArray());
        Assert.All(notes, note => Assert.Equal("A/uno.jpg", note.PhotoRelPath));
        Assert.All(notes, note => Assert.Equal("A", note.FolderRelPath));
        Assert.DoesNotContain(other, notes.Select(note => note.Recording.Id));
    }

    [Fact]
    public void MergeOfTwoNoSpeechNotesStaysNoSpeechAndKeepsTheModel()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        WriteTone(Path.Combine(session.AudioDir, "uno.mp3"), 1);
        WriteTone(Path.Combine(session.AudioDir, "dos.mp3"), 1);
        long first = session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, "uno.mp3", 1000, 1000,
            TranscriptState: TranscriptState.NoSpeech, TranscriptModel: "whisper"));
        session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, "dos.mp3", 1000, 1010,
            TranscriptState: TranscriptState.NoSpeech, TranscriptModel: "whisper"));
        var notes = new AudioNotes(session);

        long merged = notes.MergeWithNext(first);

        Recording row = session.Db.Catalog.GetRecording(merged)!;
        Assert.Equal(TranscriptState.NoSpeech, row.TranscriptState);
        Assert.Equal("whisper", row.TranscriptModel);

        session.Db.Undo.Undo();
        Assert.Equal(2, session.Db.Catalog.GetRecordings(photoId).Count);
        Assert.All(session.Db.Catalog.GetRecordings(photoId),
            recording => Assert.Equal("whisper", recording.TranscriptModel));
    }

    [Fact]
    public void UndoRestoresTranscriptModelAndError()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        WriteTone(Path.Combine(session.AudioDir, "voz.mp3"), 1);
        long id = session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, "voz.mp3", 1000, 1000,
            TranscriptModel: "whisper", TranscriptError: "falló"));
        long missing = session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, "fantasma.mp3", 1000, 2000,
            TranscriptModel: "otro", TranscriptError: "sin fichero"));
        var notes = new AudioNotes(session);

        notes.Delete(id);
        notes.ForgetMissing(missing);
        Assert.Null(session.Db.Catalog.GetRecording(id));
        Assert.Null(session.Db.Catalog.GetRecording(missing));

        session.Db.Undo.Undo();
        session.Db.Undo.Undo();

        Assert.Equal("whisper", session.Db.Catalog.GetRecording(id)!.TranscriptModel);
        Assert.Equal("falló", session.Db.Catalog.GetRecording(id)!.TranscriptError);
        Assert.Equal("otro", session.Db.Catalog.GetRecording(missing)!.TranscriptModel);
        Assert.Equal("sin fichero", session.Db.Catalog.GetRecording(missing)!.TranscriptError);
    }

    private static long InsertPhoto(CollectionSession session, string relPath)
    {
        long folderId = session.Db.Catalog.EnsureFolder("A");
        return session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, relPath));
    }

    private static long AddNote(CollectionSession session, long photoId, string fileName, int durationMs,
        long createdUtc)
    {
        WriteTone(Path.Combine(session.AudioDir, fileName), durationMs / 1000.0);
        return session.Db.Catalog.AddRecording(photoId, fileName, durationMs, createdUtc);
    }

    private static long AddTitledNote(CollectionSession session, long photoId, string fileName, int durationMs,
        long createdUtc, string? title, string? transcript)
    {
        WriteTone(Path.Combine(session.AudioDir, fileName), durationMs / 1000.0);
        return session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, fileName, durationMs, createdUtc,
            Title: title, TranscriptState: transcript is null ? TranscriptState.Pending : TranscriptState.Done,
            TranscriptText: transcript));
    }

    private static double DurationSeconds(string path)
    {
        using var reader = new Mp3FileReader(path);
        return reader.TotalTime.TotalSeconds;
    }

    private static byte[] FrameBytes(string path)
    {
        Mp3FileInfo info = Mp3Frames.Read(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new MemoryStream();
        foreach (Mp3FrameRange frame in info.Frames)
        {
            stream.Position = frame.Offset;
            byte[] buffer = new byte[frame.Length];
            stream.ReadExactly(buffer);
            output.Write(buffer);
        }
        return output.ToArray();
    }

    private static void WriteTone(string path, double seconds)
    {
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new LameMP3FileWriter(path, format, 320);
        int samples = Math.Max(1, (int)(44100 * seconds));
        byte[] buffer = new byte[samples * 2];
        for (int index = 0; index < samples; index++)
        {
            short sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * index / 44100));
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
    }

    private static void WriteWav(string path, double seconds)
    {
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        int samples = Math.Max(1, (int)(44100 * seconds));
        byte[] buffer = new byte[samples * 2];
        for (int index = 0; index < samples; index++)
        {
            short sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * index / 44100));
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
    }

    private sealed class ProgressCatcher : IProgress<double>
    {
        public double Last { get; private set; }

        public void Report(double value) => Last = value;
    }
}
