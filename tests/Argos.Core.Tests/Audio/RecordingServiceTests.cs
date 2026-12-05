using System;
using System.IO;
using System.Linq;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Audio;

public class RecordingServiceTests
{
    [Fact]
    public void SaveStoresFileInAudioDirAndAddsRowAndDeletesTemp()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session);
        var service = new RecordingService(session);

        string tempWav = Path.Combine(tmp.Root, "temp.wav");
        TimeSpan duration = Record(tempWav);

        long recordingId = service.Save(photoId, tempWav, duration);

        Assert.False(File.Exists(tempWav));

        var recording = Assert.Single(session.Db.Catalog.GetRecordings(photoId));
        Assert.Equal(recordingId, recording.Id);
        Assert.Equal(1000, recording.DurationMs);

        string path = service.AbsolutePath(recording);
        Assert.True(File.Exists(path));
        Assert.Equal(session.AudioDir, Path.GetDirectoryName(path));
        string extension = Path.GetExtension(path);
        Assert.True(extension is ".m4a" or ".wav", $"Extensión inesperada: {extension}");
    }

    [Fact]
    public void DeleteMovesFileToTrashAndUndoRestoresBoth()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session);
        var service = new RecordingService(session);

        string tempWav = Path.Combine(tmp.Root, "temp.wav");
        long recordingId = service.Save(photoId, tempWav, Record(tempWav));
        var recording = session.Db.Catalog.GetRecordings(photoId).Single();
        string original = service.AbsolutePath(recording);

        service.Delete(recordingId);

        Assert.Empty(session.Db.Catalog.GetRecordings(photoId));
        Assert.False(File.Exists(original));
        string trash = Path.Combine(session.AudioDir, "papelera", recording.FileName);
        Assert.True(File.Exists(trash));

        session.Db.Undo.Undo();

        var restored = Assert.Single(session.Db.Catalog.GetRecordings(photoId));
        Assert.Equal(recordingId, restored.Id);
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(trash));
    }

    [Fact]
    public void DeleteDoesNotOverwriteTrashedFileWithSameName()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photoId = InsertPhoto(session);
        var service = new RecordingService(session);

        const string voiceName = "voz.m4a";
        string original = Path.Combine(session.AudioDir, voiceName);

        File.WriteAllBytes(original, new byte[] { 1, 2, 3 });
        service.Delete(session.Db.Catalog.AddRecording(photoId, voiceName, 1000));

        File.WriteAllBytes(original, new byte[] { 4, 5, 6 });
        service.Delete(session.Db.Catalog.AddRecording(photoId, voiceName, 2000));

        string trashDir = Path.Combine(session.AudioDir, "papelera");
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(trashDir, voiceName)));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Path.Combine(trashDir, "voz-1.m4a")));
    }

    [Fact]
    public void CreateRecorderWithoutMicrophoneThrowsAudioDeviceException()
    {
        Assert.SkipWhen(AudioSources.HasMicrophone(),
            "El equipo tiene micrófono; no se puede probar la ausencia de dispositivo.");

        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var service = new RecordingService(session);

        var ex = Assert.Throws<AudioDeviceException>(() => service.CreateRecorder());
        Assert.Equal("No hay micrófono disponible. Conecta uno y vuelve a intentarlo.", ex.Message);
    }

    [Fact]
    public void CreateRecorderWithExplicitSourceRecords()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var service = new RecordingService(session);

        string wav = Path.Combine(tmp.Root, "nota.wav");
        var source = new FakeAudioSource(seconds: 1.0);
        using (VoiceRecorder recorder = service.CreateRecorder(source))
        {
            recorder.Start(wav);
            Assert.True(recorder.Stop().TotalSeconds > 0.9);
        }

        Assert.True(source.Started);
        Assert.True(source.Stopped);
    }

    private static long InsertPhoto(CollectionSession session)
    {
        long folderId = session.Db.Catalog.EnsureFolder("A");
        return session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, "A/a.jpg"));
    }

    private static TimeSpan Record(string tempWav)
    {
        using var recorder = new VoiceRecorder(new FakeAudioSource(seconds: 1.0));
        recorder.Start(tempWav);
        return recorder.Stop();
    }
}
