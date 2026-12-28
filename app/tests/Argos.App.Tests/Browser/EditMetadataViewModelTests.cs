using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Shell;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using System.IO;
using Xunit;

namespace Argos.App.Tests.Browser;

public class EditMetadataViewModelTests
{
    [Fact]
    public async Task CurrentDate_AllTheSameYear_ShowsTheYearAndStartsInYearMode()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var fake = new FakeMetadataExifTool();
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, fake);
        long[] ids = PhotoIds(services);
        services.Session!.Db.Catalog.SetTaken(ids, "1978-01-01T00:00:00");

        var viewModel = new EditMetadataViewModel(services, ids);

        Assert.Equal("1978", viewModel.CurrentDateText);
        Assert.Equal(DateEditMode.Year, viewModel.Mode);
        Assert.True(viewModel.IsOnlyYear);
        Assert.Equal("1978", viewModel.YearText);
        Assert.True(viewModel.IsValid);
        Assert.Equal("Editar metadatos · 2 fotos", viewModel.Title);

        services.CloseCollection();
    }

    [Fact]
    public async Task CurrentDate_AllTheSameButUnreadable_OpensAsDifferentDates()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long[] ids = PhotoIds(services);
        using (var cmd = services.Session!.Db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE photos SET taken = 'basura';";
            cmd.ExecuteNonQuery();
        }

        var viewModel = new EditMetadataViewModel(services, ids);

        Assert.Equal("Varias fechas", viewModel.CurrentDateText);
        Assert.Equal(DateEditMode.Keep, viewModel.Mode);

        services.CloseCollection();
    }

    [Fact]
    public async Task CurrentDate_WithExactTime_ShowsDayMonthYearAndTime()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();
        services.Session!.Db.Catalog.SetTaken(new[] { id }, "1985-03-12T14:30:00");

        var viewModel = new EditMetadataViewModel(services, new[] { id });

        Assert.Equal("12 de marzo de 1985, 14:30", viewModel.CurrentDateText);
        Assert.Equal(DateEditMode.Year, viewModel.Mode);
        Assert.Equal("1985", viewModel.YearText);

        services.CloseCollection();
    }

    [Fact]
    public async Task CurrentDate_WithDifferentDates_StartsWithoutChangingTheDate()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long[] ids = PhotoIds(services);
        services.Session!.Db.Catalog.SetTaken(new[] { ids[0] }, "1978-01-01T00:00:00");
        services.Session.Db.Catalog.SetTaken(new[] { ids[1] }, "1985-03-12T14:30:00");

        var viewModel = new EditMetadataViewModel(services, ids);

        Assert.StartsWith("Varias fechas (la más antigua 1978 la más reciente 12 de marzo de 1985, 14:30)",
            viewModel.CurrentDateText);
        Assert.Equal(DateEditMode.Keep, viewModel.Mode);
        Assert.True(viewModel.IsKeepDate);
        Assert.True(viewModel.IsValid);

        services.CloseCollection();
    }

    [Fact]
    public async Task CurrentDate_WithoutAnyDate_IsSinFechaAndTheYearIsEmpty()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id });

        Assert.Equal("Sin fecha", viewModel.CurrentDateText);
        Assert.Equal(DateEditMode.Year, viewModel.Mode);
        Assert.Equal(string.Empty, viewModel.YearText);
        Assert.False(viewModel.IsValid);
        Assert.Equal($"Escribe un año de cuatro cifras entre 1826 y {DateTime.Now.Year}.",
            viewModel.ValidationMessage);
        Assert.False(viewModel.SaveCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task YearOutsideTheRange_ShowsTheErrorAndDisablesSaving()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id })
        {
            Mode = DateEditMode.Year,
            YearText = "1800",
        };

        Assert.False(viewModel.IsValid);
        Assert.Contains("1826", viewModel.ValidationMessage);
        Assert.False(viewModel.SaveCommand.CanExecute(null));

        viewModel.YearText = "1978";

        Assert.True(viewModel.IsValid);
        Assert.Null(viewModel.ValidationMessage);
        Assert.True(viewModel.SaveCommand.CanExecute(null));

        services.CloseCollection();
    }

    [Fact]
    public async Task SavingTheYear_WritesEveryPhotoAndLeavesOneUndoStep()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long[] ids = PhotoIds(services);
        var viewModel = new EditMetadataViewModel(services, ids)
        {
            Mode = DateEditMode.Year,
            YearText = "1978",
        };
        bool saved = false;
        viewModel.Saved += (_, _) => saved = true;

        Assert.True(await viewModel.SaveAsync());
        await services.Metadata!.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        Assert.True(saved);
        Assert.All(ids, id => Assert.Equal("1978-01-01T00:00:00",
            services.Session!.Db.Catalog.GetPhoto(id)!.Taken));
        Assert.Equal("Fecha en 2 fotos", services.Session!.Db.Undo.UndoDescription);
        Assert.Equal(0, MetadataTestSupport.DirtyCount(services.Session));

        services.CloseCollection();
    }

    [Theory]
    [InlineData("14:30", "1985-03-12T14:30:00")]
    [InlineData("", "1985-03-12T00:00:00")]
    public async Task SavingAnExactDate_UsesTheOptionalTime(string time, string expected)
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();
        var viewModel = new EditMetadataViewModel(services, new[] { id })
        {
            Mode = DateEditMode.Exact,
            ExactDay = "12",
            ExactMonth = "3",
            ExactYear = "1985",
            ExactTime = time,
        };

        Assert.True(viewModel.IsValid);
        Assert.True(await viewModel.SaveAsync());
        await services.Metadata!.WaitForIdleAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(expected, services.Session!.Db.Catalog.GetPhoto(id)!.Taken);

        services.CloseCollection();
    }

    [Fact]
    public async Task KeepTheDate_DoesNotTouchTheCatalog()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();
        services.Session!.Db.Catalog.SetTaken(new[] { id }, "1980-05-05T10:15:00");
        string? undoBefore = services.Session.Db.Undo.UndoDescription;
        var viewModel = new EditMetadataViewModel(services, new[] { id }) { Mode = DateEditMode.Keep };
        bool saved = false;
        viewModel.Saved += (_, _) => saved = true;

        Assert.True(await viewModel.SaveAsync());

        Assert.True(saved);
        Assert.Equal("1980-05-05T10:15:00", services.Session.Db.Catalog.GetPhoto(id)!.Taken);
        Assert.Equal(undoBefore, services.Session.Db.Undo.UndoDescription);

        services.CloseCollection();
    }

    [Fact]
    public async Task ExactDateWithAnImpossibleDay_IsNotValid()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id })
        {
            Mode = DateEditMode.Exact,
            ExactDay = "31",
            ExactMonth = "2",
            ExactYear = "1985",
        };

        Assert.False(viewModel.IsValid);
        Assert.Contains("no existe", viewModel.ValidationMessage);

        services.CloseCollection();
    }

    [Fact]
    public async Task EraseGroupsWithoutPhotos_AreDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id });

        Assert.True(viewModel.CanEraseMetadata);
        Assert.Equal(0, viewModel.DateCount);
        Assert.Equal(0, viewModel.LocationCount);
        Assert.Equal(0, viewModel.RatingCount);
        Assert.False(viewModel.CanEraseDate);
        Assert.False(viewModel.CanEraseLocation);
        Assert.False(viewModel.CanEraseRating);
        Assert.False(viewModel.HasSomethingToErase);
        Assert.False(viewModel.CanErase);

        services.CloseCollection();
    }

    [Fact]
    public async Task EraseCounts_ShowHowManyPhotosHaveEachGroup()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long[] ids = PhotoIds(services);
        services.Session!.Db.Catalog.SetTaken(new[] { ids[0] }, "1978-01-01T00:00:00");
        services.Session.Db.Catalog.SetLocation(ids[1], 40.4, -3.7);
        services.Session.Db.Catalog.SetRating(new[] { ids[2] }, 3);

        var viewModel = new EditMetadataViewModel(services, ids);

        Assert.Equal(1, viewModel.DateCount);
        Assert.Equal(1, viewModel.LocationCount);
        Assert.Equal(1, viewModel.RatingCount);
        Assert.True(viewModel.CanEraseDate);
        Assert.True(viewModel.CanEraseLocation);
        Assert.True(viewModel.CanEraseRating);

        viewModel.EraseDate = true;
        Assert.Equal(1, viewModel.EraseTargetCount);
        Assert.Contains("1 foto", viewModel.EraseSummary);

        services.CloseCollection();
    }

    [Fact]
    public async Task FinalConfirmation_OnlyTurnsOnWithSi()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool(), dialogs: dialogs);
        long id = PhotoIds(services).Single();
        services.Session!.Db.Catalog.SetTaken(new[] { id }, "1978-01-01T00:00:00");
        var viewModel = new EditMetadataViewModel(services, new[] { id }) { EraseDate = true };

        Assert.True(viewModel.ConfirmErase());
        Assert.True(viewModel.IsSecondConfirmation);
        Assert.False(viewModel.CanEraseDefinitely);

        viewModel.EraseConfirmText = "no";
        Assert.False(viewModel.CanEraseDefinitely);

        viewModel.EraseConfirmText = " sí ";
        Assert.True(viewModel.IsEraseConfirmed);
        Assert.True(viewModel.CanEraseDefinitely);

        viewModel.EraseConfirmText = "SI";
        Assert.True(viewModel.CanEraseDefinitely);

        Assert.Equal("Sí", dialogs.Confirms.Single().ConfirmText);
        Assert.Equal("No", dialogs.Confirms.Single().CancelText);
        Assert.True(dialogs.Confirms.Single().Danger);

        services.CloseCollection();
    }

    [Fact]
    public async Task FirstConfirmation_No_DoesNotEraseAnything()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService { ConfirmResult = false };
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool(), dialogs: dialogs);
        long id = PhotoIds(services).Single();
        services.Session!.Db.Catalog.SetTaken(new[] { id }, "1978-01-01T00:00:00");
        var viewModel = new EditMetadataViewModel(services, new[] { id }) { EraseDate = true };

        Assert.False(viewModel.ConfirmErase());

        Assert.False(viewModel.IsSecondConfirmation);
        Assert.Equal("1978-01-01T00:00:00", services.Session.Db.Catalog.GetPhoto(id)!.Taken);
        Assert.Empty(dialogs.Infos);

        services.CloseCollection();
    }

    [Fact]
    public async Task ErasingWithSi_ClearsTheCatalogAndRaisesPhotosChanged()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool(), dialogs: dialogs);
        long id = PhotoIds(services).Single();
        services.Session!.Db.Catalog.SetTaken(new[] { id }, "1978-01-01T00:00:00");
        services.Session.Db.Catalog.SetLocation(id, 40.4, -3.7);
        services.Session.Db.Catalog.SetRating(new[] { id }, 4);
        long[] changed = Array.Empty<long>();
        services.PhotosChanged += (_, ids) => changed = ids.ToArray();
        var viewModel = new EditMetadataViewModel(services, new[] { id })
        {
            EraseDate = true,
            EraseLocation = true,
            EraseRating = true,
        };
        bool saved = false;
        viewModel.Saved += (_, _) => saved = true;

        Assert.True(viewModel.ConfirmErase());
        viewModel.EraseConfirmText = "si";
        Assert.True(await viewModel.EraseAsync());

        Assert.True(saved);
        Assert.Equal(new[] { id }, changed);
        Photo photo = services.Session.Db.Catalog.GetPhoto(id)!;
        Assert.Null(photo.Taken);
        Assert.Equal(0, photo.Rating);
        Assert.Contains("Borrado en 1 fotos; 0 no se pudieron escribir", dialogs.Infos.Single().Message);

        services.CloseCollection();
    }

    [Fact]
    public async Task WithoutExifTool_TheEraseButtonIsDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, exifTool: null, disableDiscovery: true);
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id });

        Assert.False(viewModel.CanEraseMetadata);
        Assert.Contains("ExifTool", viewModel.EraseUnavailableReason);

        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnlyCollection_DisablesTheEraseButton()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();
        services.UpdateSettings(settings => settings with
        {
            Collections = settings.Collections.Select(collection =>
                string.Equals(Path.GetFullPath(collection.Path), Path.GetFullPath(tmp.Root),
                    StringComparison.OrdinalIgnoreCase)
                    ? collection with { ReadOnly = true }
                    : collection).ToArray(),
        });
        services.CloseCollection();
        await services.OpenCollectionAsync(tmp.Root);

        var viewModel = new EditMetadataViewModel(services, new[] { id });

        Assert.True(services.Session!.ReadOnly);
        Assert.False(viewModel.CanEraseMetadata);
        Assert.Contains("solo lectura", viewModel.EraseUnavailableReason);

        services.CloseCollection();
    }

    [Fact]
    public async Task UnwritablePhoto_IsExcludedFromDateAndLocationButNotRating()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/b.webp");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long[] ids = PhotoIds(services);
        using (services.Session!.Db.SuspendMetadataTracking())
        {
            services.Session.Db.Catalog.SetTaken(ids, "1978-01-01T00:00:00");
            foreach (long id in ids)
                services.Session.Db.Catalog.SetLocation(id, 40.4, -3.7);
            services.Session.Db.Catalog.SetRating(ids, 3);
        }

        var viewModel = new EditMetadataViewModel(services, ids);
        await viewModel.WaitForEraseInfoAsync();

        Assert.Equal(0, viewModel.DateCount);
        Assert.Equal(0, viewModel.LocationCount);
        Assert.Equal(1, viewModel.RatingCount);
        Assert.False(viewModel.CanEraseDate);
        Assert.False(viewModel.CanEraseLocation);
        Assert.True(viewModel.CanEraseRating);
        Assert.Contains("sin escritura de metadatos", viewModel.RawDateNote);

        services.CloseCollection();
    }

    [Fact]
    public async Task UnreadLocation_ShowsItsReasonAndKeepsTheGroupOff()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await MetadataTestSupport.OpenAsync(tmp, new FakeMetadataExifTool());
        long id = PhotoIds(services).Single();

        var viewModel = new EditMetadataViewModel(services, new[] { id });
        await viewModel.WaitForEraseInfoAsync();

        Assert.Equal(0, viewModel.LocationCount);
        Assert.False(viewModel.CanEraseLocation);
        Assert.Contains("sin leer", viewModel.RawLocationNote);

        services.CloseCollection();
    }

    private static long[] PhotoIds(AppServices services) =>
        services.Session!.Db.Catalog.GetPhotos().OrderBy(photo => photo.Id)
            .Select(photo => photo.Id).ToArray();
}
