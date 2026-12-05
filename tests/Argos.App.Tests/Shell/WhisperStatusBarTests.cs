using System;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Settings;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Tarea 167: la barra de estado durante la descarga y cuando falta el modelo.</summary>
public class WhisperStatusBarTests
{
    [Fact]
    public async Task WithModelMissingAndPendingNotes_ShowsTheCountAndOpensSettings()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var settings = WhisperTestSupport.Settings(tmp);
        var services = new AppServices(settings, new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);

        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "uno.mp3", 1_000, 1_000);
        catalog.AddRecording(photoId, "dos.mp3", 1_000, 2_000);
        services.Transcription!.Nudge();
        await WhisperTestSupport.WaitUntilAsync(
            () => services.Transcription.Current.ModelMissing, TimeSpan.FromSeconds(10));

        Assert.Equal("2 notas sin transcribir · descarga el modelo de voz", shell.StatusText);
        Assert.True(shell.IsWhisperStatus);
        services.CloseCollection();
    }

    [Fact]
    public async Task WhileDownloading_ShowsPercentAndRemaining()
    {
        using var tmp = new TempCollection();
        var settings = WhisperTestSupport.Settings(tmp);
        var handler = new WhisperFakeHandler { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        var services = new AppServices(settings, new FakeDialogService(), whisperHandler: handler);
        var shell = new ShellViewModel(services);

        Task download = services.WhisperModel.DownloadAsync();
        try
        {
            await WhisperTestSupport.WaitUntilAsync(
                () => services.WhisperModel.Status is { State: WhisperModelState.Downloading, BytesDone: > 0 },
                TimeSpan.FromSeconds(10));

            Assert.StartsWith("Descargando Whisper · ", shell.StatusText);
            Assert.Contains(" %", shell.StatusText);
            Assert.True(shell.IsWhisperStatus);
            Assert.NotNull(shell.StatusProgress);
            Assert.True(shell.StatusProgress!.Value > 0);
        }
        finally
        {
            services.WhisperModel.Cancel();
            await download.WaitAsync(TimeSpan.FromSeconds(10));
        }

        services.DisposeWhisperModel();
    }
}
