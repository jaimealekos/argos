using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Common;
using Argos.App.Tests.People;
using Argos.App.Timeline;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Timeline;

/// <summary>
/// Construcción de filas (docs/diseno-grafico/tarea-38-linea-temporal.md §4), teclado (§7),
/// selección de la primera foto al elegir periodo (§1.5) e historial (§10) de la Línea temporal.
/// </summary>
public class TimelineViewModelTests
{
    [Fact]
    public async Task Rows_StartAtTheFirstPhotoYearAndHideEmptyYearsBeforeAndAfter()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            // La lista empieza en 1979: ni hueco 1970–1978 ni filas antes del primer año con fotos.
            Assert.Equal(TimelineRowKind.Decade, timeline.Rows[0].Kind);
            Assert.Equal(TimelineRowKind.Year, timeline.Rows[1].Kind);
            Assert.Equal("1979", timeline.Rows[1].YearText);
            Assert.DoesNotContain(timeline.Rows, row => row.Kind == TimelineRowKind.Gap
                && row.GapText.StartsWith("1970", StringComparison.Ordinal));

            // El hueco interno 1981–1987 se pliega; no hay año vacío tras el último (1989 no sale).
            Assert.Contains(timeline.Rows, row => row.Kind == TimelineRowKind.Gap
                && row.GapText == "1981\u2009–\u20091987 · sin fotos");
            Assert.DoesNotContain(timeline.Rows, row => row.Kind == TimelineRowKind.EmptyYear);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Grid_StartsSortedByDateOldestFirst()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);

            Assert.Equal(PhotoSort.DateAsc, timeline.Grid.Sort);
        }
    }

    [Fact]
    public async Task Rows_EmptDecadeIsOneRowWithATopGapAfterTheFirst()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1968.05.05 Uno/a.jpg");
        tmp.WriteJpeg("2005.06.06 Dos/b.jpg");
        var services = await PeopleTestSupport.OpenAsync(tmp);
        var timeline = new TimelineViewModel(services);
        await timeline.ReloadAsync();

        // 1970, 1980 y 1990 no tienen ninguna foto: una fila de década vacía cada una.
        Assert.Equal(3, timeline.Rows.Count(row => row.Kind == TimelineRowKind.EmptyDecade));
        Assert.Contains(timeline.Rows, row => row.DecadeText == "Años 70 · sin fotos");

        // La primera fila (cabecera de 1960) no lleva aire encima; la de 1970 sí.
        Assert.Equal(TimelineRowKind.Decade, timeline.Rows[0].Kind);
        Assert.False(timeline.Rows[0].TopGap);
        Assert.True(timeline.Rows.Single(row => row.DecadeText == "Años 70 · sin fotos").TopGap);

        // Sin fila «sin fotos» antes de 1968 (primer año con fotos) ni tras 2005 (último).
        Assert.Equal("1968", timeline.Rows[1].YearText);
        Assert.DoesNotContain(timeline.Rows, row => row.Kind == TimelineRowKind.Gap
            && row.GapText.StartsWith("2006", StringComparison.Ordinal));
        services.CloseCollection();
    }

    [Fact]
    public async Task Undated_SitsAtTheFootWithoutBarAndOutOfTheScroll()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            TimelineRow undated = timeline.UndatedRow!;
            Assert.NotNull(undated);
            Assert.Equal(1, undated.Count);
            Assert.False(undated.HasBar);
            Assert.Equal("Sin fecha", undated.YearText);
            Assert.DoesNotContain(timeline.ScrollRows, row => row.Kind == TimelineRowKind.Undated);
            services.CloseCollection();
        }
    }

    [Fact]
    public void DecadeLabel_UsesFourDigitsFrom2000()
    {
        Assert.Equal("Años 60", new DecadeLabel(1960, 1, 1960, 1960).Label);
        Assert.Equal("Años 90", new DecadeLabel(1990, 1, 1990, 1990).Label);
        Assert.Equal("Años 2000", new DecadeLabel(2000, 1, 2000, 2000).Label);
        Assert.Equal("Años 2010", new DecadeLabel(2010, 1, 2010, 2010).Label);
    }

    [Fact]
    public async Task SelectAllYears_ShowsDatedPhotosWithoutPeriod()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.SelectYearAsync(1988);
            await timeline.SelectAllYearsAsync();

            Assert.True(timeline.AllYearsSelected);
            Assert.Null(timeline.SelectedYear);
            Assert.Null(timeline.SelectedDecade);
            Assert.False(timeline.UndatedSelected);
            Assert.Equal("Todos los años", timeline.HeaderTitle);
            Assert.EndsWith(" con fecha", timeline.DatedSummaryText);
            Assert.Null(timeline.Filter.Filter.YearFrom);
            Assert.Null(timeline.Filter.Filter.YearTo);
            Assert.False(timeline.Filter.Filter.Undated);

            // Cuatro fotos tienen fecha; la de «Sin fecha» queda fuera.
            Assert.Equal(4, timeline.Grid.Cells.Count);
            Assert.DoesNotContain(timeline.Grid.Cells, cell => cell.FolderRelPath == "Sin fecha");

            // El paso se guarda y se restaura como el de un año.
            NavigationState captured = timeline.Capture();
            Assert.True(captured.AllYears);
            await timeline.SelectYearAsync(1979);
            timeline.Restore(captured);
            await timeline.WaitForPeriodAsync();
            Assert.True(timeline.AllYearsSelected);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task HeaderSubtitle_UsesThePeriodTextAndAddsTheChipShare()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.SelectYearAsync(1988);
            Assert.Equal("2 fotos", timeline.HeaderSubtitle);

            await timeline.SelectDecadeAsync(1980);
            Assert.Equal("3 fotos · de 1980 a 1988", timeline.HeaderSubtitle);

            await timeline.SelectDecadeAsync(1970);
            Assert.Equal("1 foto · en 1979", timeline.HeaderSubtitle);

            await timeline.SelectUndatedAsync();
            Assert.Equal("1 foto", timeline.HeaderSubtitle);

            // Con un chip activo añade «· x de N fotos» con N las fotos del periodo sin chips.
            long red = services.Session!.Db.Catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
            TaggingCommands.SetColor(services, new[] { red }, ColorLabel.Red);
            timeline.Filter.SetColors(new[] { ColorLabel.Red });
            await timeline.WaitForPeriodAsync();
            await timeline.SelectYearAsync(1988);
            Assert.Equal("2 fotos · 1 de 2 fotos", timeline.HeaderSubtitle);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Down_SkipsEmptyYearsAndDecadeHeadersAndEndsAtUndated()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.SelectYearAsync(1979);
            await timeline.MoveToNextYearAsync();
            Assert.Equal(1980, timeline.SelectedYear);
            await timeline.MoveToNextYearAsync();
            Assert.Equal(1988, timeline.SelectedYear);
            await timeline.MoveToNextYearAsync();
            Assert.True(timeline.UndatedSelected);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task LeftFromAYearSelectsItsDecadeAndRightEntersIt()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.SelectYearAsync(1988);
            await timeline.MoveToDecadeAsync();
            Assert.Equal(1980, timeline.SelectedDecade);
            Assert.Null(timeline.SelectedYear);

            await timeline.MoveIntoDecadeAsync();
            Assert.Equal(1980, timeline.SelectedYear);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task HomeEndAndPageKeys()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.MoveToLastAsync();
            Assert.True(timeline.UndatedSelected);

            await timeline.MoveToPreviousYearAsync();
            Assert.Equal(1988, timeline.SelectedYear);

            await timeline.MoveToFirstAsync();
            Assert.Equal(1979, timeline.SelectedYear);

            await timeline.MoveToNextDecadeAsync();
            Assert.Equal(1980, timeline.SelectedDecade);
            await timeline.MoveToPreviousDecadeAsync();
            Assert.Equal(1970, timeline.SelectedDecade);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SelectYear_SelectsTheFirstPhotoOfThePeriod()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            await timeline.SelectYearAsync(1988);

            Assert.Equal(2, timeline.Grid.Cells.Count);
            Assert.NotNull(timeline.Grid.Current);
            Assert.Equal("1988.06.06 Tres", timeline.Grid.Current!.FolderRelPath);
            Assert.Equal(timeline.Grid.Cells[0].PhotoId, timeline.Grid.Current.PhotoId);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ClearSelection_RemovesTheChosenPeriod()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();
            await timeline.SelectYearAsync(1988);
            Assert.True(timeline.HasSelection);

            await timeline.ClearSelectionAsync();

            Assert.False(timeline.HasSelection);
            Assert.Null(timeline.Filter.Filter.YearFrom);
            Assert.Null(timeline.Filter.Filter.YearTo);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task CaptureAndRestore_KeepTheYearTheSecondPhotoAndTheChips()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            // Un chip activo (solo una de las dos fotos de 1988 es roja) y la segunda foto elegida.
            long black = services.Session!.Db.Catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
            TaggingCommands.SetColor(services, new[] { black }, ColorLabel.Red);
            timeline.Filter.SetColors(new[] { ColorLabel.Red });
            await timeline.WaitForPeriodAsync();
            await timeline.SelectYearAsync(1988);
            Assert.Single(timeline.Grid.Cells);
            timeline.Grid.SelectSingle(timeline.Grid.Cells[0]);
            long photoId = timeline.Grid.Current!.PhotoId;

            NavigationState captured = timeline.Capture();
            Assert.Equal(Screen.Timeline, captured.Screen);
            Assert.Equal(1988, captured.Year);
            Assert.Equal(photoId, captured.PhotoId);
            Assert.Contains(ColorLabel.Red, captured.Filter!.Colors);

            // Se cambia de periodo y de chip; al restaurar vuelven el año, la foto y el chip.
            await timeline.SelectYearAsync(1979);
            timeline.Filter.ClearAll();
            await timeline.WaitForPeriodAsync();
            timeline.Restore(captured);
            await timeline.WaitForPeriodAsync();

            Assert.Equal(1988, timeline.SelectedYear);
            Assert.Single(timeline.Grid.Cells);
            Assert.Equal(photoId, timeline.Grid.Current!.PhotoId);
            Assert.Contains(ColorLabel.Red, timeline.Filter.Filter.Colors);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Reload_WhenTheQueryFails_ShowsAVisibleMessage()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

        // Cierra la conexión compartida: cualquier consulta a partir de aquí falla.
        ConnectionBreaker.Close(services.Session!.Db.Catalog.Connection);

        try
        {
            await timeline.ReloadAsync();
            Assert.Contains(dialogs.Errors, error => error.Title == "No puedo actualizar la línea temporal");
        }
        finally
        {
            services.Session!.Db.Catalog.Connection.Open();
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Chip_RecountsAndBarsFollowTheFilter()
    {
        (TempCollection tmp, AppServices services) = await OpenTimelineAsync();
        using (tmp)
        {
            var timeline = new TimelineViewModel(services);
            await timeline.ReloadAsync();

            // Sin chip: 1988 tiene dos fotos.
            Assert.Equal(2, timeline.Rows.Single(row => row.Kind == TimelineRowKind.Year && row.Year == 1988).Count);

            // Con el chip «rojo» solo cuenta la foto marcada: el recuento baja a 1.
            long red = services.Session!.Db.Catalog.GetPhotoByPath("1988.06.06 Tres/1988-a.jpg")!.Id;
            TaggingCommands.SetColor(services, new[] { red }, ColorLabel.Red);
            timeline.Filter.SetColors(new[] { ColorLabel.Red });
            await timeline.WaitForPeriodAsync();

            Assert.Equal(1, timeline.Years.Single(cell => cell.Year == 1988).Count);
            Assert.Equal("1", timeline.Rows.Single(row => row.Kind == TimelineRowKind.Year && row.Year == 1988).CountText);
            services.CloseCollection();
        }
    }

    /// <summary>Abre una colección temporal con la colección estándar de la línea temporal.</summary>
    private static async Task<(TempCollection Tmp, AppServices Services)> OpenTimelineAsync()
    {
        var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        return (tmp, await PeopleTestSupport.OpenAsync(tmp));
    }
}
