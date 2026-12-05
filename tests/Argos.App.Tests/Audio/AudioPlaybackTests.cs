using System.IO;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>Pruebas del reproductor y de la onda sin MediaPlayer ni altavoces.</summary>
public class AudioPlaybackTests
{
    [Fact]
    public async Task OpenPhoto_LoadsTheFirstNotePaused_AndEmptyPhotoStops()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        catalog.AddRecording(photos[0].Id, "voz-1.wav", 5000);
        catalog.AddRecording(photos[0].Id, "voz-2.wav", 7000);

        var backend = new FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };

        await viewModel.OpenPhoto(photos[0].Id);

        Assert.Equal(2, viewModel.Notes.Count);
        Assert.True(viewModel.HasNotes);
        Assert.True(viewModel.HasMultiple);
        Assert.Equal("1 / 2", viewModel.IndexText);
        Assert.False(playback.IsPlaying);
        Assert.Equal("voz-1.wav", Path.GetFileName(playback.Current!.AbsolutePath));

        await viewModel.OpenPhoto(photos[1].Id);
        Assert.Empty(viewModel.Notes);
        Assert.False(viewModel.HasNotes);
        Assert.Null(playback.Current);
        services.CloseCollection();
    }

    [Fact]
    public async Task PlayCurrent_AfterSeekOnTheWaveform_PlaysFromThatPoint()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.Session.Db.Catalog.AddRecording(photoId, "voz-1.wav", 9000);
        var backend = new FakeAudioBackend { DurationValue = TimeSpan.FromSeconds(9) };
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(photoId);
        Assert.False(playback.IsPlaying);

        playback.Seek(TimeSpan.FromSeconds(4));
        viewModel.PlayCurrent();

        Assert.True(playback.IsPlaying);
        Assert.Equal(TimeSpan.FromSeconds(4), backend.Position);
        services.CloseCollection();
    }

    [Fact]
    public async Task Open_StopsThePreviousNote_SoOnlyOneSounds()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "voz-1.wav", 5000);
        catalog.AddRecording(photoId, "voz-2.wav", 7000);
        var backend = new FakeAudioBackend { DurationValue = TimeSpan.FromSeconds(5) };
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(photoId, playFirst: true);

        viewModel.PlayRow(viewModel.Notes[1]);

        Assert.Equal("voz-2.wav", Path.GetFileName(backend.OpenedPath!));
        Assert.True(backend.StopCount >= 1);
        Assert.Equal(TimeSpan.FromMilliseconds(150), AudioPlayback.FadeOut);
        services.CloseCollection();
    }

    [Fact]
    public async Task Stop_ClearsTheCurrentNote_AndDisposeClosesTheBackend()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        catalogRecording(services);
        var backend = new FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(services.Session!.Db.Catalog.GetPhotos().Single().Id, playFirst: true);

        playback.Stop();
        Assert.Null(playback.Current);
        Assert.False(backend.IsPlaying);

        playback.Dispose();
        Assert.True(backend.Disposed);
        playback.Open(viewModel.CurrentNote ?? throw new InvalidOperationException(), play: true);
        Assert.Null(playback.Current);
        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnlyCollection_DoesNotTryToMarkListened()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var writable = await BrowserTestSupport.OpenAsync(tmp);
        long photoId = writable.Session!.Db.Catalog.GetPhotos().Single().Id;
        long recordingId = writable.Session.Db.Catalog.AddRecording(photoId, "voz.wav", 100_000);
        writable.CloseCollection();

        var services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);
        var backend = new FakeAudioBackend { DurationValue = TimeSpan.FromSeconds(100) };
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(photoId);

        playback.Seek(TimeSpan.FromSeconds(90));

        Assert.True(services.Session!.ReadOnly);
        Assert.Null(services.Session.Db.Catalog.GetRecording(recordingId)!.ListenedUtc);
        services.CloseCollection();
    }

    [Fact]
    public async Task NoteWithoutARow_IsNeverMarkedAsListened()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        Directory.CreateDirectory(services.Session!.AudioDir);
        string path = Path.Combine(services.Session.AudioDir, "suelto.mp3");
        File.WriteAllBytes(path, Array.Empty<byte>());
        var dialogs = (FakeDialogService)services.Dialogs;
        var backend = new FakeAudioBackend { DurationValue = TimeSpan.FromSeconds(10) };
        var playback = new AudioPlayback(services, backend);
        var note = new AudioNote(new Recording(0, 0, "suelto.mp3", 10_000, 0),
            path, string.Empty, string.Empty, 0, FileExists: true);

        playback.Open(note, play: true);
        playback.Seek(TimeSpan.FromSeconds(9));
        await Task.Delay(300);

        Assert.Empty(dialogs.Errors);
        services.CloseCollection();
    }

    [Fact]
    public async Task PlayNextInQueue_OpensTheFollowingNote()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "voz-1.wav", 5000);
        catalog.AddRecording(photoId, "voz-2.wav", 7000);
        var backend = new FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(photoId, playFirst: true);

        playback.PlayNextInQueue();

        Assert.Equal("voz-2.wav", Path.GetFileName(playback.Current!.AbsolutePath));
        Assert.True(playback.IsPlaying);
        services.CloseCollection();
    }

    [Fact]
    public void WaveformClickAtThreeQuartersOfFourMinutes_GivesThreeMinutes()
    {
        TimeSpan position = WaveformGeometry.PositionFromX(300, 400, TimeSpan.FromMinutes(4));

        Assert.Equal(TimeSpan.FromMinutes(3), position);
        Assert.True((position - TimeSpan.FromMinutes(3)).Duration() <= TimeSpan.FromMilliseconds(10));
    }

    [Fact]
    public async Task Transcript_ReadsSegmentsAndStateFromTheDatabase()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        long id = catalog.AddRecording(photoId, "voz.wav", 10_000);
        catalog.SetTranscriptResult(id, TranscriptState.Done, "hola mundo",
            "modelo", new[] { new TranscriptSegment(0, 4000, "hola"), new TranscriptSegment(4000, 9000, "mundo") });

        var playback = new AudioPlayback(services, new FakeAudioBackend());
        var viewModel = new AudioStripViewModel(services, playback) { PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null), FileExists = _ => true };
        await viewModel.OpenPhoto(photoId);
        viewModel.ToggleTranscriptCommand.Execute(null);

        Assert.True(viewModel.HasSegments);
        Assert.Equal(2, viewModel.TranscriptSegments.Count);
        Assert.Equal(TranscriptState.Done, viewModel.TranscriptState);
        services.CloseCollection();
    }

    [Fact]
    public async Task NotesWithoutAudio_AreListedButNeverOpenedOrDrawn()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "vacia.wav", 0);
        catalog.AddRecording(photoId, "falta.wav", 5000);
        catalog.AddRecording(photoId, "buena.wav", 7000);

        var backend = new FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        var peaksAsked = new List<string>();
        var viewModel = new AudioStripViewModel(services, playback)
        {
            PeaksLoader = note =>
            {
                peaksAsked.Add(Path.GetFileName(note.AbsolutePath));
                return Task.FromResult<WaveformPeaks?>(null);
            },
            FileExists = path => !path.EndsWith("falta.wav", StringComparison.Ordinal),
        };

        await viewModel.OpenPhoto(photoId);

        Assert.Equal(new[] { 1, 2, 3 }, viewModel.Notes.Select(row => row.Number));
        Assert.Equal(new[] { true, true, false }, viewModel.Notes.Select(row => row.IsMissing));
        Assert.Equal("buena.wav", Path.GetFileName(backend.OpenedPath!));

        viewModel.PlayRow(viewModel.Notes[0]);

        Assert.Null(playback.Current);
        Assert.False(viewModel.IsPlaying);
        Assert.False(viewModel.CanRetry);
        Assert.Contains("no tiene audio", viewModel.TranscriptStatusText);
        Assert.Equal(new[] { "buena.wav" }, peaksAsked);
        services.CloseCollection();
    }

    [Fact]
    public async Task PhotoWithoutNotes_ClearsTheTranscriptStateOfThePreviousPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long id = catalog.AddRecording(photos[0].Id, "voz.wav", 5000);
        catalog.SetTranscriptResult(id, TranscriptState.Failed, null, "modelo", Array.Empty<TranscriptSegment>());

        var viewModel = new AudioStripViewModel(services, new AudioPlayback(services, new FakeAudioBackend()))
        {
            PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null),
            FileExists = _ => true,
        };
        await viewModel.OpenPhoto(photos[0].Id);
        Assert.Equal(TranscriptState.Failed, viewModel.TranscriptState);

        await viewModel.OpenPhoto(photos[1].Id);

        Assert.Equal(TranscriptState.Pending, viewModel.TranscriptState);
        Assert.False(viewModel.CanRetry);
        Assert.Equal(string.Empty, viewModel.TranscriptStatusText);
        services.CloseCollection();
    }

    private static void catalogRecording(AppServices services)
    {
        var catalog = services.Session!.Db.Catalog;
        catalog.AddRecording(catalog.GetPhotos().Single().Id, "voz.wav", 10_000);
    }

    internal sealed class FakeAudioBackend : IAudioPlaybackBackend, IAudioPlaybackFailureSource
    {
        public event EventHandler? Ended;

        public event EventHandler<Exception>? Failed;

        public int OpenCount { get; private set; }

        public void Fail(Exception error)
        {
            IsPlaying = false;
            Failed?.Invoke(this, error);
        }

        public bool IsPlaying { get; private set; }

        public TimeSpan Position { get; private set; }

        public TimeSpan DurationValue { get; set; } = TimeSpan.Zero;

        public TimeSpan Duration => DurationValue;

        public double SpeedRatio { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public string? OpenedPath { get; private set; }

        public int StopCount { get; private set; }

        public bool Disposed { get; private set; }

        public void Open(string path, bool play)
        {
            OpenedPath = path;
            OpenCount++;
            Position = TimeSpan.Zero;
            IsPlaying = play;
        }

        public void Play() => IsPlaying = true;

        public void Pause() => IsPlaying = false;

        public void Stop()
        {
            StopCount++;
            IsPlaying = false;
            Position = TimeSpan.Zero;
        }

        public void Seek(TimeSpan position)
        {
            Position = position;
            if (DurationValue > TimeSpan.Zero && position >= DurationValue)
                Ended?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() => Disposed = true;
    }
}
