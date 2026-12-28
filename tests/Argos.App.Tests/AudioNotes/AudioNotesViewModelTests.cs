using System;
using System.IO;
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
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.AudioNotes;

/// <summary>La lista, los filtros, el resumen, el relato y la búsqueda de la pantalla.</summary>
public class AudioNotesViewModelTests
{
    [Fact]
    public async Task SessionGroupingAndSummaryMatchTheCatalogue()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        catalog.AddRecording(photos[0].Id, "a.mp3", 60_000, 1_000);
        catalog.AddRecording(photos[0].Id, "b.mp3", 60_000, 1_100);
        catalog.AddRecording(photos[1].Id, "c.mp3", 60_000, 1_200);
        catalog.AddRecording(photos[1].Id, "d.mp3", 60_000, 10_000);
        catalog.AddRecording(photos[0].Id, "e.mp3", 60_000, 10_100);
        Directory.CreateDirectory(services.Session.AudioDir);
        foreach (string name in new[] { "a.mp3", "b.mp3", "c.mp3", "d.mp3", "e.mp3" })
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, name), Array.Empty<byte>());
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));

        await viewModel.ReloadAsync();

        Assert.Equal(AudioNotesGrouping.Session, viewModel.GroupBy);
        Assert.Equal(2, viewModel.Groups.Count);
        Assert.Equal("5 notas · 5 min · 2 fotos · 2 sesiones · 5 sin escuchar · 5 por transcribir",
            viewModel.SummaryText);
        services.CloseCollection();
    }

    [Fact]
    public async Task OpenInBrowser_AsksForThePhotoFolderWithThePhotoSelected_AndTheTreeFollows()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single(photo => photo.FileName == "2.jpg").Id;
        catalog.AddRecording(photoId, "nota.mp3", 5_000, 1_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        var browser = new BrowserViewModel(services);
        browser.Tree.SelectPath("A");

        viewModel.OpenInBrowser(viewModel.Notes.Single());

        BrowserNavigation? request = services.Navigation.TakePendingBrowser();
        Assert.NotNull(request);
        Assert.Equal(photoId, request!.SelectPhotoId);
        browser.ApplyNavigationFilter(request.Filter);
        Assert.Equal("B", browser.Tree.Selected?.RelPath);
        Assert.Equal("B", browser.Filter.Filter.FolderRelPath);
        Assert.False(browser.Filter.Filter.IncludeSubfolders);
        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task ShortFilterKeepsOnlyUnderThreeSecondsAndCombinesWithOrder()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "tres.mp3", 3_000, 1_000);
        catalog.AddRecording(photoId, "una.mp3", 1_200, 2_000);
        catalog.AddRecording(photoId, "larga.mp3", 130_000, 3_000);
        catalog.AddRecording(photoId, "dos.mp3", 2_900, 4_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        viewModel.OnlyShort = true;

        Assert.Equal(new[] { 1_200, 2_900 }, viewModel.Notes.Select(note => note.DurationMs).OrderBy(value => value));

        viewModel.OnlyShort = false;
        viewModel.OrderBy = AudioNotesOrder.Duration;

        Assert.Equal(new[] { 1_200, 2_900, 3_000, 130_000 }, viewModel.Notes.Select(note => note.DurationMs));
        services.CloseCollection();
    }

    [Fact]
    public async Task FolderAndPersonFiltersCombine()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long personId = catalog.CreatePerson("Abuela");
        catalog.InsertFace(new NewFace(photos[0].Id, new NormRect(0.1, 0.1, 0.2, 0.2), personId,
            FaceState.Confirmed, FaceSource.Manual, null));
        catalog.AddRecording(photos[0].Id, "a.mp3", 60_000, 1_000);
        catalog.AddRecording(photos[1].Id, "b.mp3", 60_000, 2_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        viewModel.FolderFilter = "A";
        Assert.Single(viewModel.Notes);

        viewModel.FolderFilter = null;
        viewModel.PersonFilter = personId;
        AudioNoteListItem row = Assert.Single(viewModel.Notes);
        Assert.Contains("Abuela", row.Persons);

        viewModel.GroupBy = AudioNotesGrouping.Person;
        Assert.Equal("Abuela", viewModel.Groups.Single(group => !group.IsSpecial).Header);
        services.CloseCollection();
    }

    [Fact]
    public async Task StoryAdvancesToTheNextNoteAndChangesThePhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long first = catalog.AddRecording(photos[0].Id, "uno.mp3", 1_000, 1_000);
        long second = catalog.AddRecording(photos[1].Id, "dos.mp3", 1_000, 2_000);
        catalog.AddRecording(photos[2].Id, "tres.mp3", 1_000, 3_000);
        var backend = new FakeAudioBackend();
        var playback = new AudioPlayback(services, backend);
        var viewModel = new AudioNotesViewModel(services, playback);
        viewModel.Audio.FileExists = _ => true;
        await viewModel.ReloadAsync();

        viewModel.PlayStory(viewModel.Notes);

        Assert.True(viewModel.IsStory);
        Assert.Equal(first, playback.Current!.Recording.Id);
        Assert.Equal(photos[0].Id, viewModel.SelectedRow!.PhotoId);

        backend.RaiseEnded();

        Assert.Equal(second, playback.Current!.Recording.Id);
        Assert.Equal(photos[1].Id, viewModel.SelectedRow!.PhotoId);

        viewModel.StopStory();

        Assert.False(viewModel.IsStory);
        Assert.Null(playback.Current);
        services.CloseCollection();
    }

    [Fact]
    public async Task TextFilterFindsTranscriptsAndShowsTheSnippetUnderTheRow()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long recordingId = catalog.AddRecording(photos[0].Id, "voz.mp3", 10_000, 1_000);
        catalog.AddRecording(photos[1].Id, "otra.mp3", 10_000, 2_000);
        catalog.SetTranscriptResult(recordingId, TranscriptState.Done, "la boda de la abuela",
            "modelo", new[] { new TranscriptSegment(0, 5_000, "la boda de la abuela") });
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        viewModel.SearchText = "boda";
        await viewModel.ReloadAsync();

        AudioNoteListItem row = Assert.Single(viewModel.Notes);
        Assert.Equal(recordingId, row.RecordingId);
        Assert.Contains("boda", row.Snippet, StringComparison.OrdinalIgnoreCase);
        services.CloseCollection();
    }

    [Fact]
    public async Task ControlAndShiftSelectRowsAndBatchActionsUseTheSelection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        long first = catalog.AddRecording(photoId, "uno.mp3", 1_000, 1_000);
        long second = catalog.AddRecording(photoId, "dos.mp3", 1_000, 2_000);
        long third = catalog.AddRecording(photoId, "tres.mp3", 1_000, 3_000);
        long fourth = catalog.AddRecording(photoId, "cuatro.mp3", 1_000, 4_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        AudioNoteListItem[] rows = viewModel.Notes.ToArray();

        viewModel.SelectRow(rows[0], ctrl: false, shift: false);
        Assert.Single(viewModel.Selection);

        viewModel.SelectRow(rows[2], ctrl: true, shift: false);
        Assert.Equal(2, viewModel.SelectionCount);
        Assert.True(viewModel.HasMultipleSelection);

        viewModel.SelectRow(rows[3], ctrl: false, shift: true);
        Assert.Equal(new[] { third, fourth }, viewModel.Selection.Select(row => row.RecordingId));

        await viewModel.MarkListenedAsync(viewModel.RowsForAction());
        Assert.NotNull(catalog.GetRecording(third)!.ListenedUtc);
        Assert.NotNull(catalog.GetRecording(fourth)!.ListenedUtc);
        Assert.Null(catalog.GetRecording(first)!.ListenedUtc);
        Assert.Null(catalog.GetRecording(second)!.ListenedUtc);

        viewModel.SelectRow(rows[0], ctrl: false, shift: false);
        Assert.Single(viewModel.Selection);
        Assert.False(viewModel.HasMultipleSelection);
        services.CloseCollection();
    }

    [Fact]
    public async Task ContextMenuOnASelectedRow_KeepsTheSelection_AndDeletesEveryNote()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.ConfirmResult = true;
        dialogs.PromptResult = "SI";
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        Directory.CreateDirectory(services.Session.AudioDir);
        foreach (string name in new[] { "uno.mp3", "dos.mp3", "tres.mp3" })
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, name), new byte[] { 1 });
        long first = catalog.AddRecording(photoId, "uno.mp3", 1_000, 1_000);
        long second = catalog.AddRecording(photoId, "dos.mp3", 1_000, 2_000);
        long third = catalog.AddRecording(photoId, "tres.mp3", 1_000, 3_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        AudioNoteListItem[] rows = viewModel.Notes.ToArray();

        viewModel.SelectRow(rows[0], ctrl: false, shift: false);
        viewModel.SelectRow(rows[2], ctrl: true, shift: false);
        viewModel.SelectForContextMenu(rows[2]);
        Assert.Equal(2, viewModel.RowsForAction().Count);

        await viewModel.DeleteSelectedAsync();

        Assert.Null(catalog.GetRecording(first));
        Assert.Null(catalog.GetRecording(third));
        Assert.NotNull(catalog.GetRecording(second));
        Assert.Contains("2 notas borradas.", dialogs.Toasts);
        services.CloseCollection();
    }

    [Fact]
    public async Task ContextMenuOnAnUnselectedRow_SelectsOnlyThatRow()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "uno.mp3", 1_000, 1_000);
        long second = catalog.AddRecording(photoId, "dos.mp3", 1_000, 2_000);
        catalog.AddRecording(photoId, "tres.mp3", 1_000, 3_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        AudioNoteListItem[] rows = viewModel.Notes.ToArray();

        viewModel.SelectRow(rows[0], ctrl: false, shift: false);
        viewModel.SelectRow(rows[2], ctrl: true, shift: false);
        viewModel.SelectForContextMenu(rows[1]);

        Assert.Equal(new[] { second }, viewModel.RowsForAction().Select(row => row.RecordingId));
        services.CloseCollection();
    }

    [Fact]
    public async Task ForgetMissingRemovesTheRowFromTheList()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "fantasma.mp3", 1_000, 1_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        await viewModel.ForgetMissingAsync(Assert.Single(viewModel.Notes));
        await viewModel.ReloadAsync();

        Assert.Empty(viewModel.Notes);
        services.CloseCollection();
    }

    [Fact]
    public async Task MissingFilesAppearInTheReviewGroupAndAreStillListed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "fantasma.mp3", 1_000, 1_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));

        await viewModel.ReloadAsync();

        AudioNotesGroup review = Assert.Single(viewModel.Groups.Where(group => group.Kind == AudioNotesGroupKind.MissingFile));
        Assert.Single(review.Rows);
        Assert.True(review.Rows[0].IsMissingFile);
        services.CloseCollection();
    }

    [Fact]
    public async Task DeletingAnOrphanWithoutTheWrittenWordDoesNotTouchTheFile()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        catalog.AddRecording(catalog.GetPhotos().Single().Id, "con-fila.mp3", 1_000, 1_000);
        Directory.CreateDirectory(services.Session.AudioDir);
        string loose = Path.Combine(services.Session.AudioDir, "suelto.mp3");
        File.WriteAllBytes(loose, Array.Empty<byte>());
        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.ConfirmResult = true;
        dialogs.PromptResult = "no";
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        OrphanAudioFile orphan = Assert.Single(viewModel.Groups
            .Single(group => group.Kind == AudioNotesGroupKind.MissingFile).Orphans);

        await viewModel.DeleteOrphanAsync(orphan);

        Assert.True(File.Exists(loose));
        Assert.Contains("Borrado cancelado.", dialogs.Toasts);
        services.CloseCollection();
    }

    [Fact]
    public async Task DeletingAnOrphanWithTheWrittenWordMovesItToTheTrash()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        catalog.AddRecording(catalog.GetPhotos().Single().Id, "con-fila.mp3", 1_000, 1_000);
        Directory.CreateDirectory(services.Session.AudioDir);
        string loose = Path.Combine(services.Session.AudioDir, "suelto.mp3");
        File.WriteAllBytes(loose, Array.Empty<byte>());
        var dialogs = (FakeDialogService)services.Dialogs;
        dialogs.ConfirmResult = true;
        dialogs.PromptResult = "SI";
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();
        OrphanAudioFile orphan = Assert.Single(viewModel.Groups
            .Single(group => group.Kind == AudioNotesGroupKind.MissingFile).Orphans);

        await viewModel.DeleteOrphanAsync(orphan);

        Assert.False(File.Exists(loose));
        Assert.True(File.Exists(Path.Combine(services.Session.AudioDir, "papelera", "suelto.mp3")));
        services.CloseCollection();
    }

    [Fact]
    public async Task LongTitledTextPendingAndDateFiltersCombine()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long longId = catalog.AddRecording(photos[0].Id, "larga.mp3", 130_000, 1_000);
        long shortId = catalog.AddRecording(photos[1].Id, "corta.mp3", 1_000, 100_000);
        catalog.SetRecordingTitle(longId, "Entrevista");
        catalog.SetTranscriptResult(longId, TranscriptState.Done, "hablamos de la boda",
            "modelo", new[] { new TranscriptSegment(0, 5_000, "hablamos de la boda") });
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        viewModel.OnlyLong = true;
        Assert.Equal(longId, Assert.Single(viewModel.Notes).RecordingId);

        viewModel.OnlyLong = false;
        viewModel.OnlyTitled = true;
        Assert.Equal(longId, Assert.Single(viewModel.Notes).RecordingId);
        viewModel.OnlyTitled = false;

        viewModel.OnlyWithText = true;
        Assert.Equal(longId, Assert.Single(viewModel.Notes).RecordingId);
        viewModel.OnlyWithText = false;

        viewModel.OnlyPending = true;
        Assert.Equal(shortId, Assert.Single(viewModel.Notes).RecordingId);
        viewModel.OnlyPending = false;

        DateTime day = DateTimeOffset.FromUnixTimeSeconds(100_000).LocalDateTime.Date;
        viewModel.DateFrom = day;
        viewModel.DateTo = day;
        Assert.Equal(shortId, Assert.Single(viewModel.Notes).RecordingId);
        services.CloseCollection();
    }

    [Fact]
    public async Task GroupsByFolderAndRecordingDate()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        catalog.AddRecording(photos[0].Id, "a.mp3", 1_000, 1_000);
        catalog.AddRecording(photos[1].Id, "b.mp3", 1_000, 100_000);
        var viewModel = new AudioNotesViewModel(services, new AudioPlayback(services, new FakeAudioBackend()));
        await viewModel.ReloadAsync();

        viewModel.GroupBy = AudioNotesGrouping.Folder;
        Assert.Equal(2, viewModel.Groups.Count(group => !group.IsSpecial));

        viewModel.GroupBy = AudioNotesGrouping.RecordingDate;
        Assert.Equal(2, viewModel.Groups.Count(group => !group.IsSpecial));
        services.CloseCollection();
    }

    [Fact]
    public void StoryKeepsPlayingWhenTheSelectionHasARealDispatcher()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = BrowserTestSupport.OpenAsync(tmp).GetAwaiter().GetResult();
        try
        {
            var catalog = services.Session!.Db.Catalog;
            var photos = catalog.GetPhotos();
            long first = catalog.AddRecording(photos[0].Id, "uno.mp3", 1_000, 1_000);
            long second = catalog.AddRecording(photos[1].Id, "dos.mp3", 1_000, 2_000);
            Directory.CreateDirectory(services.Session.AudioDir);
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, "uno.mp3"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(services.Session.AudioDir, "dos.mp3"), Array.Empty<byte>());

            var backend = new FakeAudioBackend();
            var playback = new AudioPlayback(services, backend);
            StaPump.Run(dispatcher =>
            {
                services.Dispatcher = dispatcher;
                var viewModel = new AudioNotesViewModel(services, playback) { Dispatcher = dispatcher };
                viewModel.Audio.Dispatcher = dispatcher;
                viewModel.ReloadAsync().GetAwaiter().GetResult();
                Assert.Equal(first, viewModel.Notes[0].RecordingId);

                viewModel.PlayStory(viewModel.Notes);
                Assert.True(StaPump.PumpUntil(dispatcher,
                    () => playback.IsPlaying && playback.Current?.Recording.Id == first,
                    TimeSpan.FromSeconds(5)), "El relato no arrancó la primera nota.");

                backend.RaiseEnded();
                Assert.True(StaPump.PumpUntil(dispatcher,
                    () => playback.IsPlaying && playback.Current?.Recording.Id == second,
                    TimeSpan.FromSeconds(5)), "El relato no avanzó a la segunda nota.");
            }, TimeSpan.FromSeconds(20));
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private sealed class FakeAudioBackend : IAudioPlaybackBackend
    {
        public event EventHandler? Ended;

        public bool IsPlaying { get; private set; }

        public TimeSpan Position { get; private set; }

        public TimeSpan Duration => TimeSpan.Zero;

        public double SpeedRatio { get; set; } = 1;

        public double Volume { get; set; } = 1;

        public void RaiseEnded() => Ended?.Invoke(this, EventArgs.Empty);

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
