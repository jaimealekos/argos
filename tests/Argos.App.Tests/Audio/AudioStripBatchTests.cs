using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Settings;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>Tarea 152: acciones en lote del menú del reproductor y su único paso de deshacer.</summary>
public class AudioStripBatchTests
{
    [Fact]
    public async Task DeleteActionRows_NeedsTheWordAndUndoesAllInOneStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, long first, long second) = AddNotes(services, writeTones: false);
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();

            dialogs.ConfirmResult = true;
            dialogs.PromptResult = "no";
            await viewModel.DeleteActionRowsAsync();

            Assert.NotNull(services.Session!.Db.Catalog.GetRecording(first));
            Assert.Equal("Borrado cancelado.", dialogs.Toasts[^1]);

            dialogs.PromptResult = " SI ";
            await viewModel.DeleteActionRowsAsync();

            Assert.Null(services.Session!.Db.Catalog.GetRecording(first));
            Assert.Null(services.Session!.Db.Catalog.GetRecording(second));
            Assert.Equal("Borrar 2 notas", services.Session!.Db.Undo.UndoDescription);
            Assert.Equal("2 notas borradas.", dialogs.Toasts[^1]);
            Assert.Equal("Deshacer", dialogs.ToastDetails[^1].ActionText);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SetTitleActionRows_PromptsOnceAndUndoesAllInOneStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, long first, long second) = AddNotes(services, writeTones: false);
            services.Session!.Db.Catalog.SetRecordingTitle(first, "Uno");
            services.Session!.Db.Catalog.SetRecordingTitle(second, "Dos");
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();
            dialogs.PromptResult = "Común";

            await viewModel.SetTitleActionRowsAsync();

            Assert.Equal("Común", services.Session!.Db.Catalog.GetRecording(first)!.Title);
            Assert.Equal("Común", services.Session!.Db.Catalog.GetRecording(second)!.Title);
            Assert.Equal("Poner título a 2 notas", services.Session!.Db.Undo.UndoDescription);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task MoveActionRows_MovesAllAndUndoesInOneStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, long first, long second) = AddNotes(services, writeTones: false);
            long destination = services.Session!.Db.Catalog.GetPhotos()
                .Single(photo => photo.Id != photoId).Id;
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();

            await viewModel.MoveActionRowsToAsync(destination);

            Assert.Equal(destination, services.Session!.Db.Catalog.GetRecording(first)!.PhotoId);
            Assert.Equal(destination, services.Session!.Db.Catalog.GetRecording(second)!.PhotoId);
            Assert.Equal("Mover 2 notas", services.Session!.Db.Undo.UndoDescription);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task MergeAllActionRows_JoinsTheSelectionAndUndoesInOneStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, _, _) = AddNotes(services, writeTones: true);
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();

            await viewModel.MergeAllActionRowsAsync();

            Assert.Single(services.Session!.Db.Catalog.GetRecordings(photoId));
            Assert.Equal("Unir 2 notas", services.Session!.Db.Undo.UndoDescription);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ExportActionRows_CopiesEveryNoteAndToastsTheTotal()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, _, _) = AddNotes(services, writeTones: false);
            string target = Path.Combine(tmp.Root, "export");
            dialogs.FolderToReturn = target;
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();

            await viewModel.ExportActionRowsAsync();

            Assert.Equal(2, Directory.GetFiles(target).Length);
            Assert.Equal($"2 notas exportadas a «{target}».", dialogs.Toasts[^1]);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task MergeAllIsOnlyAvailableWithTwoOrMoreSelectedNotes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await OpenAsync(tmp, dialogs);
        try
        {
            (long photoId, _, _) = AddNotes(services, writeTones: false);
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);

            viewModel.SelectAll();
            Assert.Equal(2, viewModel.ActionRows.Count);
            Assert.True(viewModel.CanMergeAll);

            viewModel.SelectRow(viewModel.Notes[0], ctrl: false, shift: false);
            Assert.Single(viewModel.ActionRows);
            Assert.False(viewModel.CanMergeAll);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ReadOnlyCollection_DisablesTheBatchWrites()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var writer = new FakeDialogService();
        AppServices writable = await OpenAsync(tmp, writer);
        (_, _, _) = AddNotes(writable, writeTones: false);
        writable.CloseCollection();

        AppServices services = await BrowserTestSupport.OpenReadOnlyAsync(tmp);
        try
        {
            long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
            AudioStripViewModel viewModel = CreateViewModel(services);
            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();

            Assert.True(viewModel.IsReadOnly);
            Assert.False(viewModel.CanMergeAll);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static async Task<AppServices> OpenAsync(TempCollection tmp, FakeDialogService dialogs)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        return services;
    }

    private static (long PhotoId, long First, long Second) AddNotes(AppServices services, bool writeTones)
    {
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().OrderBy(photo => photo.Id).First().Id;
        long first = catalog.AddRecording(photoId, "uno.mp3", 1_000, 1_000);
        long second = catalog.AddRecording(photoId, "dos.mp3", 1_000, 2_000);
        Directory.CreateDirectory(services.Session.AudioDir);
        if (writeTones)
        {
            WriteTone(Path.Combine(services.Session.AudioDir, "uno.mp3"), 1);
            WriteTone(Path.Combine(services.Session.AudioDir, "dos.mp3"), 1);
        }
        else
        {
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, "uno.mp3"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, "dos.mp3"), new byte[] { 4, 5, 6 });
        }

        return (photoId, first, second);
    }

    private static AudioStripViewModel CreateViewModel(AppServices services) =>
        new(services, new AudioPlayback(services, new AudioPlaybackTests.FakeAudioBackend()))
        {
            Dispatcher = null,
            FileExists = _ => true,
            PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null),
        };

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
