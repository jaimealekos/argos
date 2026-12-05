using System;
using System.IO;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Audio;
using Argos.Core.Model;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>
/// Fallos del reproductor: en una unidad de red Media Foundation puede decir «no se encuentra» con el
/// fichero presente; se reintenta una vez antes de avisar.
/// </summary>
public class AudioPlaybackFailureTests
{
    private static readonly Exception NotFound = new FileNotFoundException("No se encuentra el archivo multimedia.");

    [Fact]
    public void FirstFailure_WithFilePresent_ReopensWithoutDialog()
    {
        using var tmp = new TempCollection();
        var (playback, backend, dialogs, note) = Create(tmp, writeFile: true);

        playback.Open(note, play: true);
        backend.Fail(NotFound);

        Assert.Equal(2, backend.OpenCount);
        Assert.Equal(note.AbsolutePath, backend.OpenedPath);
        Assert.True(playback.IsPlaying);
        Assert.Empty(dialogs.Errors);
        Assert.Empty(dialogs.Toasts);
    }

    [Fact]
    public void SecondFailure_OfTheSameNote_ShowsTheDialog()
    {
        using var tmp = new TempCollection();
        var (playback, backend, dialogs, note) = Create(tmp, writeFile: true);

        playback.Open(note, play: false);
        backend.Fail(NotFound);
        backend.Fail(NotFound);

        Assert.Equal(2, backend.OpenCount);
        Assert.False(playback.IsPlaying);
        Assert.Single(dialogs.Errors);
    }

    [Fact]
    public void ReopeningTheNote_AllowsANewRetry()
    {
        using var tmp = new TempCollection();
        var (playback, backend, dialogs, note) = Create(tmp, writeFile: true);

        playback.Open(note, play: false);
        backend.Fail(NotFound);
        playback.Open(note, play: false);
        backend.Fail(NotFound);

        Assert.Equal(4, backend.OpenCount);
        Assert.Empty(dialogs.Errors);
    }

    [Fact]
    public void MissingFile_ToastsWithoutRetry()
    {
        using var tmp = new TempCollection();
        var (playback, backend, dialogs, note) = Create(tmp, writeFile: false);

        playback.Open(note, play: true);
        backend.Fail(NotFound);

        Assert.Equal(1, backend.OpenCount);
        Assert.Single(dialogs.Toasts);
        Assert.Empty(dialogs.Errors);
    }

    private static (AudioPlayback Playback, AudioPlaybackTests.FakeAudioBackend Backend, FakeDialogService Dialogs, AudioNote Note)
        Create(TempCollection tmp, bool writeFile)
    {
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var backend = new AudioPlaybackTests.FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        string path = Path.Combine(tmp.Root, "nota.mp3");
        if (writeFile)
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var recording = new Recording(1, 1, "nota.mp3", 5000, 0);
        return (playback, backend, dialogs, new AudioNote(recording, path, string.Empty, string.Empty, 0, writeFile));
    }
}
