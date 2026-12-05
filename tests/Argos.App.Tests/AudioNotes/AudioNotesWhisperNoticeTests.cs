using System;
using Argos.App.Audio;
using Argos.App.AudioNotes;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Settings;
using Argos.Core.Audio;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.AudioNotes;

/// <summary>Tarea 167: aviso de la pantalla Notas de audio cuando falta el modelo de voz.</summary>
public class AudioNotesWhisperNoticeTests
{
    [Fact]
    public async Task Notice_AppearsOnlyWithModelMissingAndPendingNotes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var settings = WhisperTestSupport.Settings(tmp);
        var services = new AppServices(settings, new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        long recordingId = catalog.AddRecording(photoId, "nota.mp3", 1_000, 1_000);
        services.Transcription!.Nudge();
        await WhisperTestSupport.WaitUntilAsync(
            () => services.Transcription.Current.ModelMissing, TimeSpan.FromSeconds(10));

        using var viewModel = new AudioNotesViewModel(services,
            new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        Assert.True(viewModel.ShowMissingModelNotice);
        Assert.Equal("Para transcribir estas notas hace falta el modelo Whisper large-v3 (3,1 GB). " +
            "Se descarga una vez.", viewModel.MissingModelText);

        catalog.SetTranscriptResult(recordingId, TranscriptState.Done, "hola", "modelo",
            new[] { new TranscriptSegment(0, 1_000, "hola") });
        await viewModel.ReloadAsync();

        Assert.False(viewModel.ShowMissingModelNotice);
        services.CloseCollection();
    }

    private sealed class FakeAudioBackend : IAudioPlaybackBackend
    {
        public event EventHandler? Ended
        {
            add { }
            remove { }
        }

        public bool IsPlaying { get; private set; }

        public TimeSpan Position { get; private set; }

        public TimeSpan Duration => TimeSpan.Zero;

        public double SpeedRatio { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public void Open(string path, bool play) => IsPlaying = play;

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
