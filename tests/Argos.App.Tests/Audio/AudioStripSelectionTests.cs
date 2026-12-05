using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Audio;
using Argos.Core.Model;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>Tarea 152: selección de filas de la lista de notas del reproductor.</summary>
public class AudioStripSelectionTests
{
    [Fact]
    public void NormalClick_SelectsOnlyThatRowAndOpensIt()
    {
        AudioStripViewModel viewModel = CreateViewModel();
        AudioNoteRow[] rows = Rows();
        viewModel.Notes = rows;
        viewModel.CurrentRow = rows[0];

        viewModel.SelectRow(rows[1], ctrl: false, shift: false);

        Assert.Same(rows[1], viewModel.CurrentRow);
        Assert.Equal(new[] { rows[1] }, viewModel.SelectedRows);
        Assert.True(rows[1].IsSelected);
        Assert.False(rows[0].IsSelected);
    }

    [Fact]
    public void CtrlClick_TogglesTheRowWithoutChangingThePlayingNote()
    {
        AudioStripViewModel viewModel = CreateViewModel();
        AudioNoteRow[] rows = Rows();
        viewModel.Notes = rows;
        viewModel.CurrentRow = rows[0];
        viewModel.SelectRow(rows[0], ctrl: false, shift: false);

        viewModel.SelectRow(rows[2], ctrl: true, shift: false);

        Assert.Same(rows[0], viewModel.CurrentRow);
        Assert.Equal(new[] { rows[0], rows[2] }, viewModel.SelectedRows);

        viewModel.SelectRow(rows[2], ctrl: true, shift: false);

        Assert.Equal(new[] { rows[0] }, viewModel.SelectedRows);
    }

    [Fact]
    public void ShiftClick_SelectsTheRangeFromTheAnchorInListOrder()
    {
        AudioStripViewModel viewModel = CreateViewModel();
        AudioNoteRow[] rows = Rows();
        viewModel.Notes = rows;
        viewModel.SelectRow(rows[0], ctrl: false, shift: false);

        viewModel.SelectRow(rows[2], ctrl: false, shift: true);

        Assert.Equal(rows, viewModel.SelectedRows);
        Assert.Same(rows[0], viewModel.CurrentRow);
    }

    [Fact]
    public void CtrlA_SelectsAllAndEscape_LeavesOnlyTheCurrent()
    {
        AudioStripViewModel viewModel = CreateViewModel();
        AudioNoteRow[] rows = Rows();
        viewModel.Notes = rows;
        viewModel.CurrentRow = rows[1];
        viewModel.SelectOnlyCurrent();

        viewModel.SelectAll();

        Assert.Equal(rows, viewModel.SelectedRows);
        Assert.Equal("3 seleccionadas", viewModel.IndexText);

        viewModel.SelectOnlyCurrent();

        Assert.Equal(new[] { rows[1] }, viewModel.SelectedRows);
        Assert.Equal(new[] { rows[1] }, viewModel.ActionRows);
        Assert.All(rows, row => Assert.Equal(ReferenceEquals(row, rows[1]), row.IsSelected));
    }

    [Fact]
    public async Task ReloadingThePhoto_LeavesOnlyTheCurrentRowSelected()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        try
        {
            var catalog = services.Session!.Db.Catalog;
            long photoId = catalog.GetPhotos().Single().Id;
            for (int index = 1; index <= 3; index++)
                catalog.AddRecording(photoId, $"n{index}.mp3", 1_000, 1_000 + index);
            string audioDir = services.Session.AudioDir;
            Directory.CreateDirectory(audioDir);
            for (int index = 1; index <= 3; index++)
                File.WriteAllBytes(Path.Combine(audioDir, $"n{index}.mp3"), Array.Empty<byte>());

            var viewModel = new AudioStripViewModel(services,
                new AudioPlayback(services, new AudioPlaybackTests.FakeAudioBackend()))
            {
                Dispatcher = null,
                FileExists = _ => true,
                PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null),
            };

            await viewModel.OpenPhoto(photoId);
            viewModel.SelectAll();
            Assert.Equal(3, viewModel.SelectedRows.Count);

            await viewModel.OpenPhoto(photoId);

            Assert.Single(viewModel.SelectedRows);
            Assert.Same(viewModel.CurrentRow, viewModel.SelectedRows[0]);
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static AudioNoteRow[] Rows()
    {
        var rows = new AudioNoteRow[3];
        for (int index = 0; index < rows.Length; index++)
        {
            long id = index + 1;
            var recording = new Recording(id, 1, $"n{id}.mp3", 1_000, 1_000 + id);
            var note = new AudioNote(recording, $"C:/notas/n{id}.mp3", "A/1.jpg", "A", recording.CreatedUtc, true);
            rows[index] = new AudioNoteRow(note, index + 1);
        }

        return rows;
    }

    private static AudioStripViewModel CreateViewModel()
    {
        var services = new AppServices(new AppSettingsStore(TempSettingsPath()), new FakeDialogService());
        return new AudioStripViewModel(services,
            new AudioPlayback(services, new AudioPlaybackTests.FakeAudioBackend()))
        {
            Dispatcher = null,
            FileExists = _ => true,
            PeaksLoader = _ => Task.FromResult<WaveformPeaks?>(null),
        };
    }

    private static string TempSettingsPath() =>
        Path.Combine(Path.GetTempPath(), "argos-strip-settings-" + Guid.NewGuid().ToString("N") + ".json");
}
