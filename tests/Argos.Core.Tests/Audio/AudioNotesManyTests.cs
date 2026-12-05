using System;
using System.IO;
using System.Linq;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Tests.Storage;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 152: acciones de varias notas y unión de notas no contiguas.</summary>
public class AudioNotesManyTests
{
    [Fact]
    public void MergeAllJoinsNonContiguousNotesInPhotoOrderAndUndoRestoresAll()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long inBetween = AddNote(session, photoId, "entre.mp3", 1_000, createdUtc: 1_500);
        long first = AddNote(session, photoId, "uno.mp3", 2_000, createdUtc: 1_000);
        long second = AddNote(session, photoId, "dos.mp3", 1_000, createdUtc: 2_000);
        long third = AddNote(session, photoId, "tres.mp3", 1_000, createdUtc: 3_000);
        byte[] expected = FrameBytes(Path.Combine(session.AudioDir, "uno.mp3"))
            .Concat(FrameBytes(Path.Combine(session.AudioDir, "dos.mp3")))
            .Concat(FrameBytes(Path.Combine(session.AudioDir, "tres.mp3")))
            .ToArray();
        var notes = new AudioNotes(session);

        long merged = notes.MergeAll(new[] { third, first, second });

        Assert.Equal("Unir 3 notas", session.Db.Undo.UndoDescription);
        Recording row = session.Db.Catalog.GetRecording(merged)!;
        Assert.Equal(photoId, row.PhotoId);
        Assert.InRange(row.DurationMs, 3_800, 4_200);
        Assert.Equal(expected, FrameBytes(Path.Combine(session.AudioDir, row.FileName)));
        string mergedFileName = row.FileName;
        Assert.Equal(new[] { inBetween, merged },
            session.Db.Catalog.GetRecordings(photoId).Select(recording => recording.Id).OrderBy(id => id).ToArray());

        session.Db.Undo.Undo();

        Assert.Equal(4, session.Db.Catalog.GetRecordings(photoId).Count);
        Assert.DoesNotContain(mergedFileName,
            session.Db.Catalog.GetRecordings(photoId).Select(recording => recording.FileName));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "uno.mp3")));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "dos.mp3")));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "tres.mp3")));
    }

    [Fact]
    public void MergeAllRejectsNotesFromDifferentPhotos()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long firstPhoto = InsertPhoto(session, "A/uno.jpg");
        long secondPhoto = InsertPhoto(session, "A/dos.jpg");
        long first = AddNote(session, firstPhoto, "uno.mp3", 1_000, createdUtc: 1_000);
        long second = AddNote(session, secondPhoto, "dos.mp3", 1_000, createdUtc: 2_000);
        var notes = new AudioNotes(session);

        var error = Assert.Throws<InvalidOperationException>(() => notes.MergeAll(new[] { first, second }));

        Assert.Contains("misma foto", error.Message);
    }

    [Fact]
    public void MergeAllNeedsAtLeastTwoNotes()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long id = AddNote(session, photoId, "uno.mp3", 1_000, createdUtc: 1_000);
        var notes = new AudioNotes(session);

        Assert.Throws<InvalidOperationException>(() => notes.MergeAll(new[] { id }));
    }

    [Fact]
    public void DeleteManyIsASingleUndoStep()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long first = AddNote(session, photoId, "uno.mp3", 1_000, createdUtc: 1_000);
        long second = AddNote(session, photoId, "dos.mp3", 1_000, createdUtc: 2_000);
        long third = AddNote(session, photoId, "tres.mp3", 1_000, createdUtc: 3_000);
        var notes = new AudioNotes(session);

        notes.DeleteMany(new[] { first, second, third });

        Assert.Equal("Borrar 3 notas", session.Db.Undo.UndoDescription);
        Assert.Empty(session.Db.Catalog.GetRecordings(photoId));

        session.Db.Undo.Undo();

        Assert.Equal(3, session.Db.Catalog.GetRecordings(photoId).Count);
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "uno.mp3")));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "dos.mp3")));
        Assert.True(File.Exists(Path.Combine(session.AudioDir, "tres.mp3")));
    }

    [Fact]
    public void MoveManyToPhotoIsASingleUndoStep()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long source = InsertPhoto(session, "A/uno.jpg");
        long destination = InsertPhoto(session, "A/dos.jpg");
        long first = AddNote(session, source, "uno.mp3", 1_000, createdUtc: 1_000);
        long second = AddNote(session, source, "dos.mp3", 1_000, createdUtc: 2_000);
        var notes = new AudioNotes(session);

        notes.MoveManyToPhoto(new[] { first, second }, destination);

        Assert.Equal("Mover 2 notas", session.Db.Undo.UndoDescription);
        Assert.All(session.Db.Catalog.GetRecordings(destination),
            recording => Assert.Equal(destination, recording.PhotoId));

        session.Db.Undo.Undo();

        Assert.All(session.Db.Catalog.GetRecordings(source),
            recording => Assert.Equal(source, recording.PhotoId));
        Assert.Empty(session.Db.Catalog.GetRecordings(destination));
    }

    [Fact]
    public void SetTitleManyIsASingleUndoStep()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session, "A/foto.jpg");
        long first = AddTitledNote(session, photoId, "uno.mp3", 1_000, 1_000, "Uno");
        long second = AddTitledNote(session, photoId, "dos.mp3", 1_000, 2_000, "Dos");
        var notes = new AudioNotes(session);

        notes.SetTitleMany(new[] { first, second }, "Común");

        Assert.Equal("Poner título a 2 notas", session.Db.Undo.UndoDescription);
        Assert.Equal("Común", session.Db.Catalog.GetRecording(first)!.Title);
        Assert.Equal("Común", session.Db.Catalog.GetRecording(second)!.Title);

        session.Db.Undo.Undo();

        Assert.Equal("Uno", session.Db.Catalog.GetRecording(first)!.Title);
        Assert.Equal("Dos", session.Db.Catalog.GetRecording(second)!.Title);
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
        long createdUtc, string title)
    {
        WriteTone(Path.Combine(session.AudioDir, fileName), durationMs / 1000.0);
        return session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, fileName, durationMs, createdUtc,
            Title: title));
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
}
