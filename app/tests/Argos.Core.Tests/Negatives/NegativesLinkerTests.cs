using System.IO;
using System.Text.Json.Nodes;
using Argos.Core.Negatives;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>
/// Enlace entre los carretes de almendros.json y las carpetas de la colección: estados,
/// problemas de la hoja de revisión y operaciones de código, enlace y renombrado.
/// </summary>
public class NegativesLinkerTests
{
    [Fact]
    public void ReadReportsLinkedEmptyFolderAndNoFolderWithTheirPhotoCounts()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Hasel001"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "VaciaSinCarrete"));
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica", "Hasel", "Cajon" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "estado": "Escaneado", "notas": "con fotos" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Hasel001", "camara": "Hasel" },
                { "id": "r3", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon", "estado": "Cargado", "notas": "sin carpeta" }
              ],
              "papelera": []
            }
            """);
        var counts = new Dictionary<string, int> { ["Yashica001"] = 5, ["Hasel001"] = 0 };

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, counts);

        Assert.Equal(3, snapshot.Rolls.Count);
        RollLink linked = snapshot.Rolls.Single(roll => roll.Code == "Yashica001");
        Assert.Equal(RollLinkState.Linked, linked.State);
        Assert.Equal("Yashica001", linked.FolderRelPath);
        Assert.Equal(5, linked.PhotoCount);
        Assert.False(linked.AutoCreatedEmpty);

        RollLink empty = snapshot.Rolls.Single(roll => roll.Code == "Hasel001");
        Assert.Equal(RollLinkState.EmptyFolder, empty.State);
        Assert.Equal("Hasel001", empty.FolderRelPath);
        Assert.Equal(0, empty.PhotoCount);
        Assert.True(empty.AutoCreatedEmpty);

        RollLink orphan = snapshot.Rolls.Single(roll => roll.Code == "Cajon05");
        Assert.Equal(RollLinkState.NoFolder, orphan.State);
        Assert.Null(orphan.FolderRelPath);
        Assert.Equal(0, orphan.PhotoCount);

        Assert.DoesNotContain(snapshot.Issues, issue => issue.Kind == "scanned-without-folder");
    }

    [Fact]
    public void AnArchivedRollWithoutFolderIsAProblem()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "estado": "Archivado" }
              ],
              "papelera": []
            }
            """);

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, new Dictionary<string, int>());

        LinkIssue issue = Assert.Single(
            snapshot.Issues, item => item.Kind == "scanned-without-folder");
        Assert.Equal("Yashica001", issue.Code);
        Assert.Null(issue.FolderRelPath);
        Assert.Contains("Yashica001", issue.Message);
    }

    [Fact]
    public void PaddingAndCaseInTheCodeAreProblemsButCaseAloneStillLinks()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica3"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "yashica004"));
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica003", "camara": "Yashica", "notas": "tres" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica004", "camara": "Yashica", "notas": "cuatro" }
              ],
              "papelera": []
            }
            """);

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, new Dictionary<string, int>());

        LinkIssue duplicate = Assert.Single(
            snapshot.Issues, issue => issue.Kind == "near-duplicate");
        Assert.Equal("Yashica003", duplicate.Code);
        Assert.Equal("Yashica3", duplicate.FolderRelPath);

        RollLink four = snapshot.Rolls.Single(roll => roll.Code == "Yashica004");
        Assert.Equal("yashica004", four.FolderRelPath);
        Assert.NotEqual(RollLinkState.NoFolder, four.State);
        Assert.DoesNotContain(snapshot.Issues, issue =>
            issue.Kind == "near-duplicate" && issue.Code == "Yashica004");
    }

    [Fact]
    public void UnlinkedFoldersAreListedWithTheirPhotoCounts()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Hasel002"));
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "notas": "con fotos" }
              ],
              "papelera": []
            }
            """);
        var counts = new Dictionary<string, int> { ["Yashica001"] = 2, ["Hasel002"] = 7 };

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, counts);

        UnlinkedFolder folder = Assert.Single(snapshot.UnlinkedFolders);
        Assert.Equal("Hasel002", folder.RelPath);
        Assert.Equal(7, folder.PhotoCount);
    }

    [Fact]
    public void RenameCodeChangesTheCodeAndModAndKeepsTheDailyBackup()
    {
        using var tmp = new TempDir();
        string original = """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "notas": "guardar" }
              ],
              "papelera": []
            }
            """;
        WriteData(tmp.Root, original);

        NegativesLinker.RenameCode(tmp.Root, "r1", "Yashica002");

        JsonObject document = ReadData(tmp.Root);
        JsonObject roll = ById(document, "r1");
        Assert.Equal("Yashica002", (string?)roll["codigo"]);
        Assert.NotEqual("2026-11-19T10:00:00.000Z", (string?)roll["mod"]);
        Assert.NotEqual("2026-11-19T10:00:00.000Z", (string?)document["actualizado"]);

        string copies = Path.Combine(tmp.Root, "_argos", "almendros", "copias");
        string copy = Assert.Single(Directory.GetFiles(copies, "almendros-????-??-??.json"));
        Assert.Equal(original, File.ReadAllText(copy));
    }

    [Fact]
    public void RenameCodeRejectsACodeThatAnotherRollAlreadyHas()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon", "notas": "uno" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica003", "camara": "Yashica", "notas": "dos" }
              ],
              "papelera": []
            }
            """);
        byte[] before = File.ReadAllBytes(DataPath(tmp.Root));

        AlmendrosDataException error = Assert.Throws<AlmendrosDataException>(
            () => NegativesLinker.RenameCode(tmp.Root, "r1", "Yashica003"));

        Assert.Contains("Yashica003", error.Message);
        Assert.Contains("cámbialo antes en su ficha", error.Message);
        Assert.Equal(before, File.ReadAllBytes(DataPath(tmp.Root)));
    }

    [Fact]
    public void LinkToFolderDeletesTheAutoCreatedEmptyRollAndReturnsItsId()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica002"));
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
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica002", "camara": "Yashica" }
              ],
              "papelera": []
            }
            """);

        string? removed = NegativesLinker.LinkToFolder(tmp.Root, "r1", "Yashica002");

        Assert.Equal("r2", removed);
        JsonObject document = ReadData(tmp.Root);
        JsonObject renamed = ById(document, "r1");
        Assert.Equal("Yashica002", (string?)renamed["codigo"]);
        Assert.Equal("caja 5", (string?)renamed["notas"]);
        Assert.DoesNotContain(Carretes(document).OfType<JsonObject>(),
            roll => (string?)roll["id"] == "r2");

        JsonObject trashed = Assert.Single(((JsonArray)document["papelera"]!).OfType<JsonObject>());
        Assert.Equal("r2", (string?)trashed["k"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)trashed["mod"]));
    }

    [Fact]
    public void LinkToFolderRefusesToOverwriteARollWithData()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica002"));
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
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica002", "camara": "Yashica", "notas": "no borrar" }
              ],
              "papelera": []
            }
            """);
        byte[] before = File.ReadAllBytes(DataPath(tmp.Root));

        AlmendrosDataException error = Assert.Throws<AlmendrosDataException>(
            () => NegativesLinker.LinkToFolder(tmp.Root, "r1", "Yashica002"));

        Assert.Contains("Yashica002 tiene datos", error.Message);
        Assert.Contains("Fusiónalos a mano", error.Message);
        Assert.Equal(before, File.ReadAllBytes(DataPath(tmp.Root)));
    }

    [Fact]
    public void FollowFolderRenameWithoutTheOldRollReturnsFalseAndTouchesNothing()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "notas": "uno" }
              ],
              "papelera": []
            }
            """);
        byte[] before = File.ReadAllBytes(DataPath(tmp.Root));

        bool changed = NegativesLinker.FollowFolderRename(tmp.Root, "Nadie001", "Nadie002");

        Assert.False(changed);
        Assert.Equal(before, File.ReadAllBytes(DataPath(tmp.Root)));
    }

    [Fact]
    public void FollowFolderRenameRenamesAndDeletesTheAutoCreatedEmptyOccupant()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Cajon" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon", "notas": "caja 5" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon06", "camara": "Cajon" }
              ],
              "papelera": []
            }
            """);

        bool changed = NegativesLinker.FollowFolderRename(tmp.Root, "Cajon05", "Cajon06");

        Assert.True(changed);
        JsonObject document = ReadData(tmp.Root);
        JsonObject roll = ById(document, "r1");
        Assert.Equal("Cajon06", (string?)roll["codigo"]);
        Assert.Equal("caja 5", (string?)roll["notas"]);
        Assert.DoesNotContain(Carretes(document).OfType<JsonObject>(),
            item => (string?)item["id"] == "r2");
        JsonObject trashed = Assert.Single(((JsonArray)document["papelera"]!).OfType<JsonObject>());
        Assert.Equal("r2", (string?)trashed["k"]);
    }

    [Fact]
    public void FollowFolderRenameOnlyInCaseKeepsTheRollAndUpdatesItsCode()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, OneRoll("""{ "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "yashica001", "camara": "Yashica", "estado": "Archivado", "flujo": "lab" }"""));

        bool changed = NegativesLinker.FollowFolderRename(tmp.Root, "yashica001", "Yashica001");

        Assert.True(changed);
        JsonObject document = ReadData(tmp.Root);
        Assert.Single(Carretes(document));
        Assert.Equal("Yashica001", (string?)ById(document, "r1")["codigo"]);
        Assert.Empty((JsonArray)document["papelera"]!);
    }

    [Fact]
    public void LinkToFolderWithUnknownIdFailsAndTouchesNothing()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, OneRoll("""{ "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica" }"""));
        byte[] before = File.ReadAllBytes(DataPath(tmp.Root));

        var error = Assert.Throws<AlmendrosDataException>(() => NegativesLinker.LinkToFolder(tmp.Root, "r9", "Yashica002"));

        Assert.Contains("r9", error.Message);
        Assert.Equal(before, File.ReadAllBytes(DataPath(tmp.Root)));
    }

    [Fact]
    public void ALinkedFolderWithoutPhotosIsAnEmptyFolderProblem()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, OneRoll("""{ "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "notas": "x" }"""));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, new Dictionary<string, int>());

        Assert.Equal(RollLinkState.EmptyFolder, snapshot.Rolls.Single().State);
        Assert.Contains(snapshot.Issues, issue => issue.Kind == "empty-folder" && issue.Code == "Yashica001");
    }

    private static string OneRoll(string roll) => $$"""
        {
          "app": "almendros",
          "version": 2,
          "porVersion": "1.0",
          "actualizado": "2026-11-19T10:00:00.000Z",
          "ajustes": { "flujo": "lab" },
          "camaras": [ "Yashica" ],
          "camarasMod": {},
          "carretes": [ {{roll}} ],
          "papelera": []
        }
        """;

    [Fact]
    public void WritesKeepUnknownFieldsOfRollsAndDocument()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "extra": { "a": 1 },
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica001", "camara": "Yashica", "desconocido": "guardar" }
              ],
              "papelera": []
            }
            """);

        NegativesLinker.RenameCode(tmp.Root, "r1", "Yashica002");

        JsonObject document = ReadData(tmp.Root);
        Assert.Equal(1, (int)document["extra"]!["a"]!);
        JsonObject roll = ById(document, "r1");
        Assert.Equal("guardar", (string?)roll["desconocido"]);
        Assert.Equal("Yashica002", (string?)roll["codigo"]);
    }

    [Fact]
    public void ALeftoverAutoCreatedRollWithoutFolderIsFlagged()
    {
        using var tmp = new TempDir();
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Viejo001", "camara": "Yashica" }
              ],
              "papelera": []
            }
            """);

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, new Dictionary<string, int>());

        Assert.True(snapshot.Rolls.Single().AutoCreatedEmpty);
        Assert.Single(snapshot.Issues, issue => issue.Kind == "auto-created-empty");
    }

    [Fact]
    public void WithoutDataFileTheSnapshotIsEmpty()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));

        LinkSnapshot snapshot = NegativesLinker.Read(tmp.Root, new Dictionary<string, int>());

        Assert.Empty(snapshot.Rolls);
        Assert.Empty(snapshot.UnlinkedFolders);
        Assert.Empty(snapshot.Issues);
        Assert.False(File.Exists(DataPath(tmp.Root)));
    }

    private static string DataPath(string root) =>
        Path.Combine(root, "_argos", "almendros", "almendros.json");

    private static void WriteData(string root, string json)
    {
        string directory = Path.Combine(root, "_argos", "almendros");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "almendros.json"), json);
    }

    private static JsonObject ReadData(string root) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(DataPath(root)))!;

    private static JsonArray Carretes(JsonObject document) => (JsonArray)document["carretes"]!;

    private static JsonObject ById(JsonObject document, string id) =>
        Carretes(document).OfType<JsonObject>().Single(roll => (string?)roll["id"] == id);
}
