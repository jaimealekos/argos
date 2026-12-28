using System.IO;
using System.Text.Json.Nodes;
using Argos.App.Negatives;
using Argos.App.Tests.Base;
using Argos.Core.Negatives;
using Xunit;

namespace Argos.App.Tests.Negatives;

/// <summary>
/// Órdenes <c>argos_*</c>, eventos y miniaturas de la página Negativos, con dobles de prueba para
/// no necesitar WebView2 ni una colección real.
/// </summary>
public class NegativesHostTests
{
    private const string HostName = "c0123abcd.almendros.argos";

    [Fact]
    public void LinkSnapshotBecomesJsonWithTheFieldNamesThePageExpects()
    {
        LinkSnapshot snapshot = new(
            [
                Roll("r1", "Yashica003", "Archivado", RollLinkState.Linked, "Yashica003", 34, false),
                Roll("r2", "4en1-012", "Cargado", RollLinkState.NoFolder, null, 0, false),
                Roll("r3", "Cajon05", "Cargado", RollLinkState.EmptyFolder, "Cajon05", 0, true),
            ],
            [new UnlinkedFolder("Suelta", 7), new UnlinkedFolder("Vacia", 0)],
            [
                new LinkIssue("near-duplicate", "4en1-012", "4en1-12", "parecen el mismo"),
                new LinkIssue("empty-folder", "Cajon05", "Cajon05", "está vacía"),
            ]);

        var photos = new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Yashica003"] = [11, 12],
            ["Suelta"] = [21],
        };

        JsonObject json = NegativesHost.EnlacesJson(snapshot, "Película", HostName, 41, photos);

        Assert.Equal("Película", (string?)json["coleccion"]);
        Assert.Equal(41, (int)json["totalFotos"]!);

        JsonArray rolls = Assert.IsType<JsonArray>(json["carretes"]);
        Assert.Equal(3, rolls.Count);

        JsonObject linked = Assert.IsType<JsonObject>(rolls[0]);
        Assert.Equal("r1", (string?)linked["id"]);
        Assert.Equal("enlazado", (string?)linked["enlace"]);
        Assert.Equal("Yashica003", (string?)linked["carpeta"]);
        Assert.Equal(34, (int)linked["fotos"]!);
        Assert.False((bool)linked["autoVacio"]!);
        Assert.Equal(
            new[]
            {
                $"https://mini-{HostName}/argos/miniatura/11",
                $"https://mini-{HostName}/argos/miniatura/12",
            },
            linked["miniaturas"]!.AsArray().Select(node => (string)node!).ToArray());

        JsonObject noFolder = Assert.IsType<JsonObject>(rolls[1]);
        Assert.Equal("sin-carpeta", (string?)noFolder["enlace"]);
        Assert.Null(noFolder["carpeta"]);
        Assert.Empty(noFolder["miniaturas"]!.AsArray());

        JsonObject emptyFolder = Assert.IsType<JsonObject>(rolls[2]);
        Assert.Equal("carpeta-vacia", (string?)emptyFolder["enlace"]);
        Assert.True((bool)emptyFolder["autoVacio"]!);

        JsonArray folders = Assert.IsType<JsonArray>(json["carpetasSinCarrete"]);
        JsonObject suelta = Assert.IsType<JsonObject>(folders[0]);
        Assert.Equal("Suelta", (string?)suelta["carpeta"]);
        Assert.Equal(7, (int)suelta["fotos"]!);
        Assert.Equal($"https://mini-{HostName}/argos/miniatura/21", (string?)suelta["miniatura"]);
        Assert.Null(((JsonObject)folders[1]!)["miniatura"]);

        JsonArray revision = Assert.IsType<JsonArray>(json["revision"]);
        JsonObject near = Assert.IsType<JsonObject>(revision[0]);
        Assert.Equal("near-duplicate", (string?)near["tipo"]);
        Assert.Equal("4en1-012", (string?)near["codigo"]);
        Assert.Equal("4en1-12", (string?)near["carpeta"]);
        Assert.Equal("parecen el mismo", (string?)near["mensaje"]);
    }

    [Fact]
    public async Task ArgosEnlacesReturnsTheDataProvidedByTheView()
    {
        using var tmp = new TempCollection();
        var host = new NegativesHost(tmp.Root, HostName);
        host.LoadData = () => new NegativesData(
            "Película",
            new LinkSnapshot([], [], []),
            0,
            new Dictionary<string, IReadOnlyList<long>>());

        JsonNode? json = await host.InvokeAsync("argos_enlaces", null);

        var result = Assert.IsType<JsonObject>(json);
        Assert.Equal("Película", (string?)result["coleccion"]);
        Assert.Equal(0, (int)result["totalFotos"]!);
    }

    [Fact]
    public async Task LinkingAndRenamingCallTheLinkerAndExplainADuplicateCode()
    {
        using var tmp = new TempCollection();
        Directory.CreateDirectory(tmp.PathOf("Yashica002"));
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Cajon", "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon", "notas": "caja 5" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica002", "camara": "Yashica" },
                { "id": "r3", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Hasel001", "camara": "Hasel", "notas": "otro" }
              ],
              "papelera": []
            }
            """);

        var host = new NegativesHost(tmp.Root, HostName);

        JsonNode? linked = await host.InvokeAsync("argos_enlaza",
            new JsonObject { ["id"] = "r1", ["carpeta"] = "Yashica002" });
        Assert.Equal("r2", (string?)((JsonObject)linked!)["borrado"]);
        Assert.Equal("Yashica002", (string?)Roll("r1")["codigo"]);

        await host.InvokeAsync("argos_renombra",
            new JsonObject { ["id"] = "r1", ["codigo"] = "Cajon06" });
        Assert.Equal("Cajon06", (string?)Roll("r1")["codigo"]);

        AlmendrosDataException duplicate = await Assert.ThrowsAsync<AlmendrosDataException>(
            () => host.InvokeAsync("argos_renombra",
                new JsonObject { ["id"] = "r1", ["codigo"] = "Hasel001" }));
        Assert.Contains("Hasel001", duplicate.Message);
        Assert.Contains("cámbialo antes", duplicate.Message);

        JsonObject Roll(string id) => (JsonObject)Carretes()
            .OfType<JsonObject>()
            .Single(roll => (string?)roll["id"] == id);

        JsonArray Carretes() =>
            (JsonArray)JsonNode.Parse(File.ReadAllText(DataPath(tmp.Root)))!["carretes"]!;
    }

    [Fact]
    public void ThumbnailWithANonNumericOrUnknownIdIsNotFound()
    {
        using var tmp = new TempCollection();
        var host = new NegativesHost(tmp.Root, HostName);
        host.FindThumbnail = _ => null;

        Assert.Null(host.Thumbnail($"https://mini-{HostName}/argos/miniatura/abc"));
        Assert.Null(host.Thumbnail($"https://mini-{HostName}/argos/miniatura/999"));
        Assert.Null(host.Thumbnail($"https://mini-{HostName}/argos/miniatura/0"));
        Assert.Null(host.Thumbnail($"https://otro.argos/argos/miniatura/1"));
        Assert.Null(host.Thumbnail("https://c0123abcd.almendros.argos/index.html"));
    }

    [Fact]
    public void ThumbnailUsesTheCacheBeforeGenerating()
    {
        using var tmp = new TempCollection();
        string path = tmp.PathOf("A/1.jpg");
        tmp.WriteJpeg("A/1.jpg");
        var host = new NegativesHost(tmp.Root, HostName)
        {
            FindThumbnail = _ => new NegativesThumbnail(123, path, Missing: false),
            ReadThumbnail = (_, _) => [1, 2, 3],
        };

        Assert.Equal(new byte[] { 1, 2, 3 },
            host.Thumbnail($"https://mini-{HostName}/argos/miniatura/1"));
    }

    [Fact]
    public void EventsCarryTheNamesThePageWaitsFor()
    {
        JsonObject link = NegativesHost.EventoEnlace("renombrado", "r1", "Yashica003", "Yashica03");
        Assert.Equal("enlace", (string?)link["evento"]);
        Assert.Equal("renombrado", (string?)link["tipo"]);
        Assert.Equal("r1", (string?)link["id"]);
        Assert.Equal("Yashica003", (string?)link["codigo"]);
        Assert.Equal("Yashica03", (string?)link["anterior"]);

        JsonObject tema = NegativesHost.EventoTema("oscuro",
            new Dictionary<string, string> { ["--negro"] = "#16130F" });
        Assert.Equal("tema", (string?)tema["evento"]);
        Assert.Equal("oscuro", (string?)tema["tema"]);
        Assert.Equal("#16130F", (string?)tema["vars"]!["--negro"]);

        Assert.Equal("datos-cambiados", (string?)NegativesHost.EventoDatosCambiados()["evento"]);
        Assert.Equal("enlaces-cambiados", (string?)NegativesHost.EventoEnlacesCambiados()["evento"]);
        Assert.Equal("busca", (string?)NegativesHost.EventoBusca("foma")["evento"]);
        Assert.Equal("abre-ficha", (string?)NegativesHost.EventoAbreFicha("r1")["evento"]);
    }

    [Fact]
    public void CssColorKeepsTheOpacityAtTheEnd()
    {
        Assert.Equal("#FFFFFF12", NegativesHost.CssColor(System.Windows.Media.Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)));
        Assert.Equal("#E8C268", NegativesHost.CssColor(System.Windows.Media.Color.FromRgb(0xE8, 0xC2, 0x68)));
    }

    [Fact]
    public void ThemeVariablesUseTheArgosResourcesAndFallBackWhenMissing()
    {
        var dark = NegativesHost.ThemeVariables(true, _ => null);
        Assert.Equal("#F0B48A", dark["--aviso"]);
        Assert.Equal("#0A0C12", dark["--sobre-naranja"]);

        var light = NegativesHost.ThemeVariables(false,
            key => key == "Argos.Brush.Accent" ? "#E64500" : null);
        Assert.Equal("#E64500", light["--naranja"]);
        Assert.Equal("#7A5A10", light["--naranja-texto"]);
        Assert.Equal("#8A3F08", light["--aviso"]);
    }

    [Fact]
    public void ALinkedFolderShowsAtMostFourMiniatures()
    {
        LinkSnapshot snapshot = new(
            [Roll("r1", "Yashica003", "Archivado", RollLinkState.Linked, "Yashica003", 5, false)],
            [], []);

        var photos = new Dictionary<string, IReadOnlyList<long>>
        {
            ["Yashica003"] = [11, 12, 13, 14, 15],
        };

        JsonObject json = NegativesHost.EnlacesJson(snapshot, "Película", HostName, 5, photos);
        JsonArray miniatures = ((JsonObject)json["carretes"]!.AsArray()[0]!)["miniaturas"]!.AsArray();

        Assert.Equal(4, miniatures.Count);
        Assert.Equal($"https://mini-{HostName}/argos/miniatura/11", (string?)miniatures[0]);
        Assert.Equal($"https://mini-{HostName}/argos/miniatura/14", (string?)miniatures[3]);
    }

    [Fact]
    public void AMissingPhotoHasNoThumbnail()
    {
        using var tmp = new TempCollection();
        string path = tmp.PathOf("A/1.jpg");
        tmp.WriteJpeg("A/1.jpg");
        var host = new NegativesHost(tmp.Root, HostName)
        {
            FindThumbnail = _ => new NegativesThumbnail(123, path, Missing: true),
        };

        Assert.Null(host.Thumbnail($"https://mini-{HostName}/argos/miniatura/1"));
    }

    [Fact]
    public async Task ReadOnlyCollectionRejectsLinkingAndRenaming()
    {
        using var tmp = new TempCollection();
        var host = new NegativesHost(tmp.Root, HostName) { ReadOnly = true };

        AlmendrosStoreException link = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => host.InvokeAsync("argos_enlaza", new JsonObject { ["id"] = "r1", ["carpeta"] = "A" }));
        Assert.Equal("Esta colección está abierta en solo lectura; no se pueden cambiar los carretes",
            link.Message);

        AlmendrosStoreException rename = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => host.InvokeAsync("argos_renombra", new JsonObject { ["id"] = "r1", ["codigo"] = "A" }));
        Assert.Equal("Esta colección está abierta en solo lectura; no se pueden cambiar los carretes",
            rename.Message);
    }

    [Fact]
    public async Task DatePreviewSelectsUndatedAndYearOnlyPhotosAndApplyUsesSetTaken()
    {
        using var tmp = new TempCollection();
        var snapshot = new LinkSnapshot(
            [RollWithDates("r1", "4en1-009", "25/05/78", "")], [], []);
        var host = new NegativesHost(tmp.Root, HostName)
        {
            LoadData = () => new NegativesData("Película", snapshot, 3,
                new Dictionary<string, IReadOnlyList<long>>()),
            ReadRollPhotos = _ =>
            [
                new RollPhotoEntry(1, "foto-1.jpg", null),
                new RollPhotoEntry(2, "foto-2.jpg", "1978-01-01T00:00:00"),
                new RollPhotoEntry(3, "foto-3.jpg", "1978-05-25T00:00:00"),
            ],
        };
        IReadOnlyList<long>? appliedIds = null;
        string? appliedTaken = null;
        host.ApplyTaken = (ids, taken) => { appliedIds = ids; appliedTaken = taken; };

        JsonObject preview = Assert.IsType<JsonObject>(await host.InvokeAsync(
            "argos_fechas_previa", new JsonObject { ["id"] = "r1" }));

        Assert.True((bool)preview["aplicable"]!);
        Assert.Equal("1978-05-25", (string?)preview["fecha"]);
        Assert.Equal("cargado", (string?)preview["fuente"]);
        Assert.Equal(3, (int)preview["total"]!);
        Assert.Equal(1, (int)preview["completas"]!);
        JsonArray photos = Assert.IsType<JsonArray>(preview["fotos"]);
        Assert.Equal(2, photos.Count);
        Assert.Equal("foto-1.jpg", (string?)photos[0]!["nombre"]);
        Assert.Null(photos[0]!["actual"]);

        JsonObject apply = Assert.IsType<JsonObject>(await host.InvokeAsync(
            "argos_fechas_aplica", new JsonObject { ["id"] = "r1" }));

        Assert.Equal(2, (int)apply["fotos"]!);
        Assert.Equal(new long[] { 1, 2 }, appliedIds);
        Assert.Equal("1978-05-25T00:00:00", appliedTaken);
    }

    [Fact]
    public async Task ApplyingDatesRecalculatesAndNeverOverwritesAFullDate()
    {
        using var tmp = new TempCollection();
        var snapshot = new LinkSnapshot(
            [RollWithDates("r1", "4en1-009", "25/05/78", "")], [], []);
        var photos = new List<RollPhotoEntry>
        {
            new(1, "foto-1.jpg", null),
            new(2, "foto-2.jpg", "1978-01-01T00:00:00"),
        };
        var host = new NegativesHost(tmp.Root, HostName)
        {
            LoadData = () => new NegativesData("Película", snapshot, 2,
                new Dictionary<string, IReadOnlyList<long>>()),
            ReadRollPhotos = _ => photos,
        };
        IReadOnlyList<long>? appliedIds = null;
        host.ApplyTaken = (ids, _) => appliedIds = ids;

        await host.InvokeAsync("argos_fechas_previa", new JsonObject { ["id"] = "r1" });

        // Entre la previa y el «Aplicar», la primera foto recibe una fecha completa.
        photos[0] = new RollPhotoEntry(1, "foto-1.jpg", "1978-05-25T00:00:00");

        JsonObject apply = Assert.IsType<JsonObject>(await host.InvokeAsync(
            "argos_fechas_aplica", new JsonObject { ["id"] = "r1" }));

        Assert.Equal(new long[] { 2 }, appliedIds);
        Assert.Equal(1, (int)apply["fotos"]!);
        Assert.Equal(1, (int)apply["completas"]!);
    }

    [Fact]
    public async Task AnUnreadableRollDateSaysWhyItCannotBeApplied()
    {
        using var tmp = new TempCollection();
        var snapshot = new LinkSnapshot(
            [RollWithDates("r1", "4en1-009", "¿antes del viaje?", "")], [], []);
        var host = new NegativesHost(tmp.Root, HostName)
        {
            LoadData = () => new NegativesData("Película", snapshot, 0,
                new Dictionary<string, IReadOnlyList<long>>()),
            ReadRollPhotos = _ => [],
        };

        JsonObject preview = Assert.IsType<JsonObject>(await host.InvokeAsync(
            "argos_fechas_previa", new JsonObject { ["id"] = "r1" }));

        Assert.False((bool)preview["aplicable"]!);
        string motive = (string)preview["motivo"]!;
        Assert.Contains("no se entiende", motive);
        Assert.Contains("25/05/78", motive);
    }

    [Fact]
    public async Task FilmContactSheetAndInterviewOnlyRunOnLinkedRolls()
    {
        using var tmp = new TempCollection();
        var snapshot = new LinkSnapshot(
            [
                RollWithDates("r1", "4en1-009", "25/05/78", ""),
                Roll("r2", "Suelto", "Cargado", RollLinkState.NoFolder, null, 0, false),
            ],
            [], []);
        var host = new NegativesHost(tmp.Root, HostName)
        {
            LoadData = () => new NegativesData("Película", snapshot, 2,
                new Dictionary<string, IReadOnlyList<long>>()),
            ReadRollPhotos = _ => [new RollPhotoEntry(1, "a.jpg", null), new RollPhotoEntry(2, "b.jpg", null)],
            SaveFilmToPhotos = _ => Task.FromResult<IReadOnlyList<string>>(["b.jpg: error"]),
        };
        bool contact = false, interview = false;
        host.PrintContactSheet = _ => { contact = true; return Task.CompletedTask; };
        host.StartInterview = _ => { interview = true; return Task.CompletedTask; };

        JsonObject xmp = Assert.IsType<JsonObject>(await host.InvokeAsync(
            "argos_xmp_carrete", new JsonObject { ["id"] = "r1" }));
        Assert.Equal(2, (int)xmp["fotos"]!);
        Assert.Equal("b.jpg: error", (string?)xmp["errores"]![0]);

        await host.InvokeAsync("argos_contactos", new JsonObject { ["id"] = "r1" });
        await host.InvokeAsync("argos_entrevista", new JsonObject { ["id"] = "r1" });
        Assert.True(contact);
        Assert.True(interview);

        await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => host.InvokeAsync("argos_contactos", new JsonObject { ["id"] = "r2" }));
    }

    [Fact]
    public async Task ApplyingDatesWithoutAPreviewIsAnExplicitError()
    {
        using var tmp = new TempCollection();
        var snapshot = new LinkSnapshot(
            [RollWithDates("r1", "4en1-009", "25/05/78", "")], [], []);
        var host = new NegativesHost(tmp.Root, HostName)
        {
            LoadData = () => new NegativesData("Película", snapshot, 0,
                new Dictionary<string, IReadOnlyList<long>>()),
            ReadRollPhotos = _ => [],
        };

        AlmendrosStoreException error = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => host.InvokeAsync("argos_fechas_aplica", new JsonObject { ["id"] = "r1" }));

        Assert.Contains("vuelve a pulsar", error.Message);
    }

    private static RollLink RollWithDates(string id, string code, string loaded, string finished) =>
        new(id, code, "Yashica", "Fomapan 100", "", "Archivado", "35mm", "36", loaded, finished, "", "", "", "", "notas",
            RollLinkState.Linked, code, 3, false);

    private static RollLink Roll(string id, string code, string status, RollLinkState state,
        string? folder, int photos, bool autoEmpty) =>
        new(id, code, "Yashica", "Fomapan 100", "", status, "35mm", "36", "", "", "", "", "", "", "",
            state, folder, photos, autoEmpty);

    private static string DataPath(string root) =>
        Path.Combine(root, "_argos", "almendros", "almendros.json");

    private static void WriteData(string root, string json)
    {
        string directory = Path.Combine(root, "_argos", "almendros");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "almendros.json"), json);
    }
}
