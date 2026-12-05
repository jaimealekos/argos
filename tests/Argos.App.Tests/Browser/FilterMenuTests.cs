using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Filtros a un clic (docs/diseno-grafico/tarea-39-filtros.md §2, §4): estrellas, escoger, colores,
/// caras sin nombre y nota ya no generan chip; su estado vive en la fila de filtros.
/// </summary>
public class FilterMenuTests
{
    [Fact]
    public async Task BarFilters_DoNotBuildChips()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);

        var bar = new FilterBarViewModel(services);
        bar.SetMinRating(4);
        bar.SetPicks(new[] { Pick.Accepted });
        bar.SetColors(new[] { ColorLabel.Red });
        bar.SetHasUnnamedFaces(true);
        bar.SetHasNote(true);

        Assert.Equal(4, bar.Filter.MinRating);
        Assert.Equal(new[] { Pick.Accepted }, bar.Filter.Picks);
        Assert.Equal(new[] { ColorLabel.Red }, bar.Filter.Colors);
        Assert.True(bar.Filter.HasUnnamedFaces);
        Assert.True(bar.Filter.HasNote);
        Assert.True(bar.IsRatingActive);
        Assert.True(bar.IsPickActive);
        Assert.True(bar.IsColorActive);
        Assert.True(bar.IsMarksActive);
        Assert.True(bar.HasAnyFilter);
        Assert.DoesNotContain(bar.Chips, chip => chip.Key is "rating" or "pick" or "color" or "faces" or "note");

        bar.ClearAll();
        Assert.Null(bar.Filter.MinRating);
        Assert.Empty(bar.Filter.Picks);
        Assert.Empty(bar.Filter.Colors);
        Assert.Null(bar.Filter.HasUnnamedFaces);
        Assert.Null(bar.Filter.HasNote);
        Assert.False(bar.HasAnyFilter);
        services.CloseCollection();
    }

    [Fact]
    public async Task SavedFilters_AreSavedAppliedAndDeleted()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService { PromptResult = "Favoritas" };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);

        var bar = new FilterBarViewModel(services);
        bar.SetMinRating(4);
        bar.SaveFilterCommand.Execute(null);
        Assert.Contains(bar.SavedFilters, filter => filter.Name == "Favoritas");

        bar.ClearAll();
        Assert.Null(bar.Filter.MinRating);

        long id = bar.SavedFilters.Single(filter => filter.Name == "Favoritas").Id;
        bar.ApplySavedFilter(id);
        Assert.Equal(4, bar.Filter.MinRating);
        Assert.True(bar.IsRatingActive);
        Assert.Equal(id, bar.MatchingSavedFilterId);

        bar.DeleteSavedFilter(id);
        Assert.DoesNotContain(bar.SavedFilters, filter => filter.Name == "Favoritas");
        services.CloseCollection();
    }

    [Fact]
    public async Task SimilarTo_AddsARemovableChip()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);

        var bar = new FilterBarViewModel(services);
        bar.SetSimilarTo(7, "retrato.jpg");

        Assert.Equal(7, bar.SimilarPhotoId);
        Assert.Contains(bar.Chips, chip => chip.Key == "similar");

        bar.RemoveChip("similar");

        Assert.Null(bar.SimilarPhotoId);
        Assert.DoesNotContain(bar.Chips, chip => chip.Key == "similar");
        services.CloseCollection();
    }

    [Fact]
    public async Task PeopleMode_AppearsWithTwoPeopleAndSwitches()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);

        var bar = new FilterBarViewModel(services);
        bar.AddPerson(1);
        Assert.False(bar.ShowPeopleMode);

        bar.AddPerson(2);
        Assert.True(bar.ShowPeopleMode);
        Assert.True(bar.PeopleModeAll);

        bar.PeopleModeAny = true;

        Assert.Equal(PeopleMode.Any, bar.Filter.PeopleMode);
        Assert.False(bar.PeopleModeAll);
        Assert.True(bar.PeopleModeAny);
        services.CloseCollection();
    }
}
