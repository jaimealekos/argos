using System.IO;
using System.Net;
using Argos.App.Common;
using Argos.App.Settings;
using Argos.App.Tests.Base;
using Argos.Core.Audio;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Settings;

/// <summary>Tarea 167: la sección «Transcripción de voz» y sus textos por estado.</summary>
public class WhisperModelSectionTests
{
    private const long TotalBytes = 3_095_033_483;

    [Fact]
    public void Text_UsesTheContractWordingForEveryState()
    {
        Assert.Equal(WhisperModelText.NotInstalled, WhisperModelText.Status(
            new WhisperModelStatus(WhisperModelState.NotInstalled, null, 0, TotalBytes, 0, null, null, null)));

        Assert.Equal("Instalado en C:\\modelos\\ggml-large-v3.bin.", WhisperModelText.Status(
            new WhisperModelStatus(WhisperModelState.Installed, "C:\\modelos\\ggml-large-v3.bin",
                TotalBytes, TotalBytes, 0, null, null, null)));

        Assert.Equal("Descargando · 1,2 de 3,1 GB · 12 MB/s · quedan unos 3 min",
            WhisperModelText.Status(new WhisperModelStatus(WhisperModelState.Downloading, null,
                1_200_000_000, TotalBytes, 12_000_000, TimeSpan.FromMinutes(3), null, null)));

        Assert.Equal("Comprobando el fichero…", WhisperModelText.Status(
            new WhisperModelStatus(WhisperModelState.Verifying, null, TotalBytes, TotalBytes, 0, null,
                null, null)));

        Assert.Equal("La descarga llegó dañada; vuelve a intentarlo", WhisperModelText.Status(
            new WhisperModelStatus(WhisperModelState.Failed, null, 0, TotalBytes, 0, null, null,
                "La descarga llegó dañada; vuelve a intentarlo")));

        Assert.Equal("Descargando Whisper · 39 % · quedan unos 3 min",
            WhisperModelText.StatusBar(new WhisperModelStatus(WhisperModelState.Downloading, null,
                1_200_000_000, TotalBytes, 12_000_000, TimeSpan.FromMinutes(3), null, null)));

        Assert.Equal("2 notas sin transcribir · descarga el modelo de voz",
            WhisperModelText.MissingPending(2));
        Assert.Equal("1 nota sin transcribir · descarga el modelo de voz",
            WhisperModelText.MissingPending(1));
        Assert.Equal("Para transcribir estas notas hace falta el modelo Whisper large-v3 (3,1 GB). " +
            "Se descarga una vez.", WhisperModelText.MissingModelNotice);
    }

    [Fact]
    public void MissingModel_OffersTheDownloadButton()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler();
        using var store = CreateStore(tmp, handler);
        using var viewModel = new WhisperModelViewModel(store);

        Assert.Equal(WhisperModelText.NotInstalled, viewModel.StatusText);
        Assert.Equal("Descargar (3,1 GB)", viewModel.ActionText);
        Assert.False(viewModel.IsProgressVisible);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Downloading_OffersCancelAndShowsProgress()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        using var store = CreateStore(tmp, handler);
        using var viewModel = new WhisperModelViewModel(store);

        Task download = store.DownloadAsync();
        try
        {
            await WhisperTestSupport.WaitUntilAsync(
                () => store.Status is { State: WhisperModelState.Downloading, BytesDone: > 0 },
                TimeSpan.FromSeconds(10));

            Assert.StartsWith("Descargando · ", viewModel.StatusText);
            Assert.Equal("Cancelar", viewModel.ActionText);
            Assert.True(viewModel.IsProgressVisible);
            Assert.True(viewModel.IsBusy);
            Assert.True(viewModel.Progress > 0);
        }
        finally
        {
            store.Cancel();
            await download.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task ActionCommand_CancelsWhileDownloading()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        using var store = CreateStore(tmp, handler);
        using var viewModel = new WhisperModelViewModel(store);

        viewModel.WhisperActionCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => store.Status is { State: WhisperModelState.Downloading, BytesDone: > 0 },
            TimeSpan.FromSeconds(10));

        Assert.True(viewModel.WhisperActionCommand.CanExecute(null));
        viewModel.WhisperActionCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => store.Status.State == WhisperModelState.NotInstalled,
            TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ActionCommand_ShowsUnexpectedExceptionInsteadOfThrowing()
    {
        using var tmp = new TempCollection();
        const string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var settings = WhisperTestSupport.Settings(tmp, sha256: hash);
        string installDirectory = Path.Combine(tmp.Root, "whisper");
        Directory.CreateDirectory(installDirectory);
        File.WriteAllBytes(WhisperTestSupport.InstalledPath(tmp.Root), new byte[] { 1, 2, 3 });
        var handler = new WhisperFakeHandler
        {
            Throw = new InvalidOperationException("fallo de prueba"),
        };
        using var store = new WhisperModelStore(settings.Load().Transcriber, installDirectory, tmp.Root, handler);
        using var viewModel = new WhisperModelViewModel(store);

        viewModel.WhisperActionCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => viewModel.StatusText.Contains("fallo de prueba", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10));

        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Contains("No se pudo comprobar si hay versión nueva del modelo", viewModel.StatusText);
    }

    [Fact]
    public async Task Installed_ShowsPathAndSearchesUpdates()
    {
        using var tmp = new TempCollection();
        const string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var settings = WhisperTestSupport.Settings(tmp, sha256: hash);
        string installDirectory = Path.Combine(tmp.Root, "whisper");
        Directory.CreateDirectory(installDirectory);
        string path = WhisperTestSupport.InstalledPath(tmp.Root);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });

        var handler = new WhisperFakeHandler { ServerHash = hash };
        using var store = new WhisperModelStore(settings.Load().Transcriber, installDirectory, tmp.Root, handler);
        using var viewModel = new WhisperModelViewModel(store);

        Assert.Equal($"Instalado en {path}.", viewModel.StatusText);
        Assert.Equal("Buscar actualización", viewModel.ActionText);

        viewModel.WhisperActionCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => store.Status.UpdateAvailable == false, TimeSpan.FromSeconds(10));
        Assert.Equal("Actualizado", viewModel.ActionText);

        handler.ServerHash = new string('b', 64);
        viewModel.WhisperActionCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => store.Status.UpdateAvailable == true, TimeSpan.FromSeconds(10));
        Assert.Equal("Actualizar", viewModel.ActionText);
    }

    [Fact]
    public async Task FailedDownload_OffersRetryAndKeepsTheError()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler { Status = HttpStatusCode.InternalServerError };
        using var store = CreateStore(tmp, handler, maxAttempts: 1);
        using var viewModel = new WhisperModelViewModel(store);

        viewModel.DownloadCommand.Execute(null);
        await WhisperTestSupport.WaitUntilAsync(
            () => store.Status.State == WhisperModelState.Failed, TimeSpan.FromSeconds(10));

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.Equal("Reintentar", viewModel.ActionText);
        Assert.Contains("500", viewModel.StatusText);
        Assert.False(viewModel.IsBusy);
    }

    private static WhisperModelStore CreateStore(TempCollection tmp, WhisperFakeHandler handler,
        int maxAttempts = 200)
    {
        var settings = WhisperTestSupport.Settings(tmp, maxAttempts: maxAttempts);
        return new WhisperModelStore(settings.Load().Transcriber, Path.Combine(tmp.Root, "whisper"),
            tmp.Root, handler);
    }
}
