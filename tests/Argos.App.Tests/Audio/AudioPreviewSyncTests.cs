using Argos.App.Audio;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>
/// Notas de la vista previa al cambiar de foto: se cargan aunque el reproductor esté
/// cerrado. La carrera de cargas no se puede probar aquí: en pruebas la carga es síncrona.
/// </summary>
public class AudioPreviewSyncTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SelectingAPhoto_LoadsItsNotes_EvenWithThePlayerClosed()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);
        browser.Workspace.Audio.FileExists = _ => true;
        browser.Workspace.Audio.PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        long photoId = browser.Grid.Cells[0].PhotoId;
        services.Session!.Db.Catalog.AddRecording(photoId, "voz.wav", 5000);

        browser.Grid.SelectSingle(browser.Grid.Cells[0]);
        await WaitUntil(() => browser.Workspace.Audio.HasNotes);

        Assert.False(browser.Workspace.IsAudioOpen);
        Assert.False(browser.Workspace.Audio.IsPlaying);
        Assert.Equal("1", browser.Workspace.Audio.Notes[0].Number.ToString());

        browser.Workspace.IsAudioOpen = true;
        Assert.True(browser.Workspace.IsAudioVisible);
        services.CloseCollection();
    }

    /// <summary>
    /// Tareas 158 y 159: el troceado de la entrevista avisa de las notas nuevas; si la foto de la
    /// vista previa no tenía ninguna, el reproductor se despliega solo. Con notas previas no.
    /// </summary>
    [Fact]
    public async Task FirstRecordedNote_OpensThePlayer_OnlyIfThePhotoHadNone()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);
        browser.Workspace.Audio.FileExists = _ => true;
        browser.Workspace.Audio.PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        long photoId = browser.Grid.Cells[0].PhotoId;

        // La carga inicial (sin notas) tiene que haber terminado: si no, recogería ella la nota nueva.
        var loaded = new TaskCompletionSource();
        browser.Workspace.Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioStripViewModel.HasNotes))
                loaded.TrySetResult();
        };
        browser.Grid.SelectSingle(browser.Grid.Cells[0]);
        await loaded.Task.WaitAsync(Timeout);
        Assert.False(browser.Workspace.Audio.HasNotes);

        services.Session!.Db.Catalog.AddRecording(photoId, "voz.wav", 5000);
        services.AudioNotes!.NotifyAdded(new[] { photoId });
        await WaitUntil(() => browser.Workspace.IsAudioOpen);
        Assert.True(browser.Workspace.Audio.HasNotes);

        browser.Workspace.IsAudioOpen = false;
        services.Session.Db.Catalog.AddRecording(photoId, "voz2.wav", 5000);
        services.AudioNotes.NotifyAdded(new[] { photoId });
        await WaitUntil(() => browser.Workspace.Audio.Notes.Count == 2);
        Assert.False(browser.Workspace.IsAudioOpen);
        services.CloseCollection();
    }

    /// <summary>Tarea 165: borrar la última nota de una foto quita el micrófono de su miniatura al momento.</summary>
    [Fact]
    public async Task DeletingTheLastNote_ClearsTheThumbnailMicrophone()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        long photoId = browser.Grid.Cells[0].PhotoId;
        long first = services.Session!.Db.Catalog.AddRecording(photoId, "voz.wav", 5000);
        long second = services.Session.Db.Catalog.AddRecording(photoId, "voz2.wav", 5000);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        PhotoCell cell = browser.Grid.Cells.Single(item => item.PhotoId == photoId);
        Assert.True(cell.HasAudio);

        services.AudioNotes!.Delete(first);
        await Task.Delay(100);
        Assert.True(cell.HasAudio);

        services.AudioNotes.Delete(second);
        await WaitUntil(() => !cell.HasAudio);
        services.CloseCollection();
    }

    /// <summary>
    /// Tarea 166: el modo de notas sigue activado al cambiar de foto; el reproductor sale en las
    /// fotos con notas y no en las que no tienen. No se activa en una foto sin notas; el
    /// micrófono lo apaga para todas.
    /// </summary>
    [Fact]
    public async Task AudioMode_PersistsAcrossPhotos_UntilTheMicrophoneTurnsItOff()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);
        PhotoWorkspaceViewModel workspace = browser.Workspace;
        workspace.Audio.FileExists = _ => true;
        workspace.Audio.PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        services.Session!.Db.Catalog.AddRecording(browser.Grid.Cells[0].PhotoId, "voz.wav", 5000);
        services.Session.Db.Catalog.AddRecording(browser.Grid.Cells[2].PhotoId, "voz2.wav", 5000);
        await browser.Grid.ApplyAsync(new PhotoFilter());
        PhotoCell withNotes = browser.Grid.Cells[0], without = browser.Grid.Cells[1], other = browser.Grid.Cells[2];

        browser.Grid.SelectSingle(without);
        workspace.ToggleAudio();
        Assert.False(workspace.IsAudioOpen);

        browser.Grid.SelectSingle(withNotes);
        workspace.ToggleAudio();
        await WaitUntil(() => workspace.IsAudioVisible);

        browser.Grid.SelectSingle(without);
        await WaitUntil(() => !workspace.Audio.HasNotes);
        Assert.True(workspace.IsAudioOpen);
        Assert.False(workspace.IsAudioVisible);

        browser.Grid.SelectSingle(other);
        await WaitUntil(() => workspace.IsAudioVisible);

        workspace.ToggleAudio();
        Assert.False(workspace.IsAudioOpen);
        browser.Grid.SelectSingle(withNotes);
        await WaitUntil(() => workspace.Audio.HasNotes);
        Assert.False(workspace.IsAudioVisible);
        services.CloseCollection();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime limit = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "La condición no se cumplió a tiempo.");
            await Task.Delay(20);
        }
    }
}
