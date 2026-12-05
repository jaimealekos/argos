using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Settings;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Tarea 167: al instalar el modelo, AppServices retoma la cola de transcripción.</summary>
public class WhisperAppServicesTests
{
    [Fact]
    public async Task InstallingTheModel_StartsTheTranscriptionQueue()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        byte[] model = new byte[4096];
        Random.Shared.NextBytes(model);
        string hash = Convert.ToHexString(SHA256.HashData(model)).ToLowerInvariant();
        var settings = WhisperTestSupport.Settings(tmp, model.Length, hash);
        var handler = new WhisperFakeHandler { Body = model };
        var services = new AppServices(settings, new FakeDialogService(), whisperHandler: handler);

        try
        {
            await services.OpenCollectionAsync(tmp.Root);
            var catalog = services.Session!.Db.Catalog;
            long photoId = catalog.GetPhotos().Single().Id;
            catalog.AddRecording(photoId, "nota.mp3", 1_000, 1_000);
            services.Transcription!.Nudge();
            await WhisperTestSupport.WaitUntilAsync(
                () => services.Transcription.Current.ModelMissing, TimeSpan.FromSeconds(10));

            await services.WhisperModel.DownloadAsync();

            Assert.Equal(WhisperModelState.Installed, services.WhisperModel.Status.State);
            // Start() vuelve a evaluar la cola: con el modelo ya instalado deja de faltar.
            await WhisperTestSupport.WaitUntilAsync(
                () => !services.Transcription.Current.ModelMissing, TimeSpan.FromSeconds(10));
        }
        finally
        {
            services.CloseCollection();
            services.DisposeWhisperModel();
        }
    }
}
