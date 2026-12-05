using System;
using System.Linq;
using System.Threading.Tasks;
using Argos.App.Audio;
using Argos.App.AudioNotes;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.AudioNotes;

/// <summary>Tarea 129 E: «Dicho en notas» en la caja de búsqueda y salto al segmento.</summary>
public class AudioNotesSearchTests
{
    [Fact]
    public async Task SearchingATranscribedWordOffersItAndNavigatesToTheAudioScreen()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        long recordingId = catalog.AddRecording(photoId, "voz.mp3", 10_000, 1_000);
        catalog.SetTranscriptResult(recordingId, TranscriptState.Done, "la boda de la abuela",
            "modelo", new[] { new TranscriptSegment(4_000, 8_000, "la boda de la abuela") });
        var bar = new FilterBarViewModel(services);

        bar.SearchText = "boda";

        SearchSuggestion suggestion = Assert.Single(bar.Suggestions.Where(item => item.Kind == "transcript"));
        Assert.Contains("boda", suggestion.Snippet, StringComparison.OrdinalIgnoreCase);

        bar.Accept(suggestion, openPhotos: false);

        AudioNotesNavigation? request = services.Navigation.TakePendingAudioNotes();
        Assert.NotNull(request);
        Assert.Equal(recordingId, request.RecordingId);
        Assert.Equal(photoId, request.PhotoId);
        Assert.Equal(4_000, request.StartMs);
        Assert.Equal(string.Empty, bar.SearchText);
        services.CloseCollection();
    }

    [Fact]
    public async Task ChoosingAHitOpensTheNoteAndPlaysFromTheSegment()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        long recordingId = catalog.AddRecording(photoId, "voz.mp3", 10_000, 1_000);
        catalog.SetTranscriptResult(recordingId, TranscriptState.Done, "la boda de la abuela",
            "modelo", new[] { new TranscriptSegment(4_000, 8_000, "la boda de la abuela") });
        var playback = new AudioPlayback(services, new FakeAudioBackend());
        var viewModel = new AudioNotesViewModel(services, playback);
        viewModel.Audio.FileExists = _ => true;

        await viewModel.ApplyNavigationAsync(new AudioNotesNavigation
        {
            RecordingId = recordingId,
            PhotoId = photoId,
            StartMs = 4_000,
        });

        Assert.Equal(recordingId, viewModel.SelectedRow!.RecordingId);
        Assert.Equal(recordingId, playback.Current!.Recording.Id);
        Assert.True(playback.IsPlaying);
        Assert.Equal(TimeSpan.FromMilliseconds(4_000), playback.Position);
        services.CloseCollection();
    }

    private sealed class FakeAudioBackend : IAudioPlaybackBackend
    {
        public event EventHandler? Ended;

        public bool IsPlaying { get; private set; }

        public TimeSpan Position { get; private set; }

        public TimeSpan Duration => TimeSpan.Zero;

        public double SpeedRatio { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public void Open(string path, bool play)
        {
            Position = TimeSpan.Zero;
            IsPlaying = play;
        }

        public void Play() => IsPlaying = true;

        public void Pause() => IsPlaying = false;

        public void Stop()
        {
            IsPlaying = false;
            Position = TimeSpan.Zero;
        }

        public void Seek(TimeSpan position) => Position = position;

        public void Dispose()
        {
        }
    }
}
