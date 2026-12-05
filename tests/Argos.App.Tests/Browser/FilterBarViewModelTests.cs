using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Browser;

public class FilterBarViewModelTests
{
    [Fact]
    public async Task Chips_CombineRemoveAndClear()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        long personId = services.Session!.Db.Catalog.CreatePerson("Carlos");

        var bar = new FilterBarViewModel(services);
        bar.AddPerson(personId);
        bar.SetMinRating(3);
        bar.SetYears(1980, 1989);

        Assert.Contains(personId, bar.Filter.PersonIds);
        Assert.Equal(3, bar.Filter.MinRating);
        Assert.Equal(1980, bar.Filter.YearFrom);
        Assert.Equal(1989, bar.Filter.YearTo);
        // Las estrellas ya no generan chip (tarea 39 §2.2): quedan persona y años.
        Assert.Equal(2, bar.Chips.Count);

        bar.RemoveChip("rating");
        Assert.Null(bar.Filter.MinRating);
        Assert.DoesNotContain(bar.Chips, chip => chip.Key == "rating");

        bar.ClearAll();
        Assert.True(bar.Filter.IsEmpty);
        Assert.Empty(bar.Chips);
        services.CloseCollection();
    }

    [Fact]
    public async Task Groups_CombineWithOrInsideAndAndBetween()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var bar = new FilterBarViewModel(services);
        bar.PickRejected = true;
        bar.PickPending = true;
        bar.ColorBlue = true;
        bar.MinRating = 3;

        // Dentro del grupo se suman (O): rechazadas o pendientes, azul.
        Assert.Equal(new[] { Pick.Rejected, Pick.Pending }, bar.Filter.Picks);
        Assert.Equal(new[] { ColorLabel.Blue }, bar.Filter.Colors);
        // Entre grupos se exige todo (Y): ≥ 3 estrellas y azul y (rechazadas o pendientes).
        Assert.Equal(3, bar.Filter.MinRating);
        Assert.True(bar.IsPickActive && bar.IsColorActive && bar.IsRatingActive);

        bar.PickRejected = false;
        Assert.Equal(new[] { Pick.Pending }, bar.Filter.Picks);

        bar.ColorBlue = false;
        Assert.Empty(bar.Filter.Colors);
        Assert.False(bar.IsColorActive);
        services.CloseCollection();
    }

    [Fact]
    public async Task ClearAll_KeepsTheScope()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Carpeta/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var bar = new FilterBarViewModel(services);
        bar.SetFolders(new[] { "Carpeta" }, includeSubfolders: false);
        bar.SetYears(1980, 1989);
        bar.AddPerson(services.Session!.Db.Catalog.CreatePerson("Carlos"));
        bar.MinRating = 4;
        bar.ColorRed = true;

        bar.ClearAll();

        // El ámbito (la carpeta elegida en el árbol) se queda; los filtros de la barra se van.
        Assert.Equal(new[] { "Carpeta" }, bar.Filter.FolderRelPaths);
        Assert.Null(bar.Filter.YearFrom);
        Assert.Null(bar.Filter.YearTo);
        Assert.Null(bar.Filter.MinRating);
        Assert.Empty(bar.Filter.Colors);
        Assert.Empty(bar.Filter.PersonIds);
        services.CloseCollection();
    }

    [Fact]
    public async Task EmptySearch_OffersEightPeopleAndFivePlaces()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        for (int index = 1; index <= 10; index++)
            catalog.CreatePerson($"Persona {index:00}");
        catalog.EnsurePlace(new[] { "España" });
        for (int index = 1; index <= 6; index++)
            catalog.EnsurePlace(new[] { "España", $"Lugar {index:00}" });

        var bar = new FilterBarViewModel(services);
        bar.RefreshSuggestions();

        Assert.Equal(8, bar.Suggestions.Count(suggestion => suggestion.Kind == "person"));
        Assert.Equal(5, bar.Suggestions.Count(suggestion => suggestion.Kind == "place"));
        services.CloseCollection();
    }

    [Fact]
    public async Task Suggestions_PrioritizePersonAndFolderAndEndWithContentAndText()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Carrete 7/foto-1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        services.Session!.Db.Catalog.CreatePerson("Carlos");

        var bar = new FilterBarViewModel(services);
        bar.SearchText = "car";

        Assert.True(bar.Suggestions.Count >= 4);
        Assert.Equal("person", bar.Suggestions[0].Kind);
        Assert.Equal("folder", bar.Suggestions[1].Kind);
        Assert.Equal("content", bar.Suggestions[^2].Kind);
        Assert.Equal("text", bar.Suggestions[^1].Kind);
        services.CloseCollection();
    }

    [Fact]
    public async Task Accept_ContentSuggestion_SetsContentQueryAndClearsBox()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var bar = new FilterBarViewModel(services);
        bar.SearchText = "playa";
        SearchSuggestion content = bar.Suggestions.Last(s => s.Kind == "content");

        bar.Accept(content);

        Assert.Equal("playa", bar.ContentQuery);
        Assert.Equal(string.Empty, bar.SearchText);
        Assert.Contains(bar.Chips, chip => chip.Key == "content");
        services.CloseCollection();
    }

    [Fact]
    public async Task SetUndated_SetsFilterAndChipAndClearsYears()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var bar = new FilterBarViewModel(services);
        bar.SetYears(1980, 1989);
        bar.SetUndated(true);

        Assert.True(bar.Filter.Undated);
        Assert.Null(bar.Filter.YearFrom);
        Assert.Null(bar.Filter.YearTo);
        Assert.Contains(bar.Chips, chip => chip.Key == "undated" && chip.Text == "Sin fecha");

        bar.SetUndated(false);
        Assert.False(bar.Filter.Undated);
        Assert.DoesNotContain(bar.Chips, chip => chip.Key == "undated");
        services.CloseCollection();
    }
}
