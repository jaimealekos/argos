using System.IO;
using Argos.App.Browser;
using Argos.App.Negatives;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Collections;
using Argos.Core.Negatives;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Negatives;

/// <summary>
/// Criterios 1–6 de negativos-integracion: sugerencias, filtro por película, información, árbol y
/// portada, con una colección normal y otra de negativos.
/// </summary>
public class NegativesIntegrationTests
{
    [Fact]
    public async Task ANormalCollectionShowsNoRollSuggestionsSectionOrTreeDots()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("4en1-009/foto-1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        Assert.Null(services.Negatives);

        var bar = new FilterBarViewModel(services);
        bar.SearchText = "foma";
        Assert.DoesNotContain(bar.Suggestions, suggestion => suggestion.Kind == "roll");
        Assert.DoesNotContain(bar.Suggestions, suggestion => suggestion.Kind == "film");

        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        var panel = new InfoPanelViewModel(services);
        panel.Show(new[] { photoId });
        Assert.Null(panel.NegativeInfo);

        var tree = new FolderTreeViewModel(services);
        Assert.All(tree.Root.Children, node =>
        {
            Assert.Null(node.RollStatusColor);
            Assert.Null(node.RollTooltip);
        });

        services.CloseCollection();
    }

    [Fact]
    public async Task SearchFomaOffersTheRollAndTheFilmWithTheContractTexts()
    {
        using var tmp = new TempCollection();
        WriteNegativesCollection(tmp);
        AppServices services = await OpenNegativesAsync(tmp);
        var bar = new FilterBarViewModel(services);

        bar.SearchText = "foma";

        SearchSuggestion roll = Assert.Single(
            bar.Suggestions.Where(suggestion => suggestion.Kind == "roll"));
        Assert.Equal("4en1-009 · Fomapan 100 · Archivado · 3 fotos", roll.Text);
        Assert.Equal("Negativos", roll.Secondary);
        Assert.Equal("r-4en1-009", roll.Value);
        Assert.Equal("#5a6169", roll.StatusColor);

        SearchSuggestion film = Assert.Single(
            bar.Suggestions.Where(suggestion => suggestion.Kind == "film"));
        Assert.Equal("Película: Fomapan 100", film.Text);
        Assert.Equal("1 carrete", film.Secondary);
        Assert.Equal("Fomapan 100", film.Value);

        services.CloseCollection();
    }

    [Fact]
    public async Task AcceptingTheFilmFillsRollFoldersAndItsChipCanBeRemoved()
    {
        using var tmp = new TempCollection();
        WriteNegativesCollection(tmp);
        AppServices services = await OpenNegativesAsync(tmp);
        var bar = new FilterBarViewModel(services);
        bar.SearchText = "foma";

        SearchSuggestion film = bar.Suggestions.First(suggestion => suggestion.Kind == "film");
        bar.Accept(film, openPhotos: false);

        Assert.Equal(new[] { "4en1-009" }, bar.Filter.RollFolders);
        Assert.Equal("Película: Fomapan 100", bar.Filter.RollLabel);
        FilterChip chip = Assert.Single(bar.Chips.Where(item => item.Key == "roll:"));
        Assert.Equal("Película: Fomapan 100", chip.Text);

        bar.RemoveChip("roll:");

        Assert.Empty(bar.Filter.RollFolders);
        Assert.Null(bar.Filter.RollLabel);
        Assert.DoesNotContain(bar.Chips, item => item.Key == "roll:");

        services.CloseCollection();
    }

    [Fact]
    public async Task APictureInARollFolderAndInItsRawSubfolderHasTheSameNegativeInfo()
    {
        using var tmp = new TempCollection();
        WriteNegativesCollection(tmp);
        AppServices services = await OpenNegativesAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long top = catalog.GetPhotoByPath("4en1-009/foto-1.jpg")!.Id;
        long raw = catalog.GetPhotoByPath("4en1-009/raw/foto-3.jpg")!.Id;
        var panel = new InfoPanelViewModel(services);

        panel.Show(new[] { top });

        NegativeInfo info = Assert.IsType<NegativeInfo>(panel.NegativeInfo);
        Assert.Equal("4en1-009", info.Code);
        Assert.Equal("Archivado", info.StatusText);
        Assert.Equal("#5a6169", info.StatusColor);
        Assert.Equal("Yashica", info.Camera);
        Assert.Equal("Fomapan 100", info.Film);
        Assert.Equal("25/05/78", info.Loaded);

        panel.Show(new[] { raw });

        NegativeInfo fromRaw = Assert.IsType<NegativeInfo>(panel.NegativeInfo);
        Assert.Equal(info.Code, fromRaw.Code);
        Assert.Equal(info.RollId, fromRaw.RollId);

        services.CloseCollection();
    }

    [Fact]
    public async Task TheChosenCoverIsSavedAndComesFirstInTheStrip()
    {
        using var tmp = new TempCollection();
        WriteNegativesCollection(tmp);
        AppServices services = await OpenNegativesAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long folderId = catalog.GetFolder("4en1-009")!.Id;
        long chosen = catalog.GetPhotoByPath("4en1-009/foto-2.jpg")!.Id;
        catalog.SetFolderCover(folderId, chosen);

        NegativesService negatives = services.Negatives!;
        NegativesData data = negatives.Load();
        RollLink roll = Assert.Single(data.Snapshot.Rolls);

        Assert.Equal(chosen, catalog.GetFolder("4en1-009")!.CoverPhotoId);
        Assert.Equal(chosen, negatives.CoverPhotoId(roll));
        Assert.Equal(chosen, data.PhotosByFolder["4en1-009"][0]);

        Assert.Equal($"https://mini-c1.almendros.argos/argos/miniatura/{chosen}",
            (string?)NegativesHost.EnlacesJson(
                data.Snapshot, data.Collection, "c1.almendros.argos", data.TotalPhotos,
                data.PhotosByFolder)["carretes"]![0]!["miniaturas"]![0]);

        services.CloseCollection();
    }

    private static async Task<AppServices> OpenNegativesAsync(TempCollection tmp)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        Assert.NotNull(services.Negatives);
        await services.Negatives!.RefreshAsync();
        return services;
    }

    private static void WriteNegativesCollection(TempCollection tmp)
    {
        tmp.WriteJpeg("4en1-009/foto-1.jpg");
        tmp.WriteJpeg("4en1-009/foto-2.jpg");
        tmp.WriteJpeg("4en1-009/raw/foto-3.jpg");
        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, true));

        string directory = Path.Combine(tmp.Root, "_argos", "almendros");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "almendros.json"), """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                {
                  "id": "r-4en1-009",
                  "mod": "2026-11-19T10:00:00.000Z",
                  "codigo": "4en1-009",
                  "camara": "Yashica",
                  "pelicula": "Fomapan 100",
                  "iso": "a 400",
                  "formato": "35mm",
                  "exposiciones": "36",
                  "estado": "Archivado",
                  "flujo": "lab",
                  "carga": "25/05/78",
                  "fin": "junio de 1978",
                  "notas": "El viaje a Foma, con la familia"
                }
              ],
              "papelera": []
            }
            """);
    }
}
