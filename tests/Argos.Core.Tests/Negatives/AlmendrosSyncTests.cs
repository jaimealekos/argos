using System.IO;
using System.Text.Json.Nodes;
using Argos.Core.Negatives;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Tarea 116: las subcarpetas se convierten en carretes sin tocar los que no tienen carpeta.</summary>
public class AlmendrosSyncTests
{
    [Fact]
    public void NewFoldersBecomeCarretesWithTheCameraDeducedFromThePrefix()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Hasel003"));
        Directory.CreateDirectory(Path.Combine(tmp.Root, "4en1-001"));
        WriteData(tmp.Root, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Hasel", "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon" }
              ],
              "papelera": []
            }
            """);

        AlmendrosSyncResult result = AlmendrosSync.SyncFromFolders(tmp.Root);

        Assert.True(result.Changed);
        Assert.Equal(new[] { "4en1-001", "Hasel003", "Yashica001" }, result.AddedFolders.OrderBy(x => x).ToArray());

        JsonObject document = ReadData(tmp.Root);
        Assert.Equal("Yashica", Code(document, "Yashica001")["camara"]!.GetValue<string>());
        Assert.Equal("Hasel", Code(document, "Hasel003")["camara"]!.GetValue<string>());
        Assert.Equal(string.Empty, Code(document, "4en1-001")["camara"]!.GetValue<string>());
        Assert.All(new[] { "Yashica001", "Hasel003", "4en1-001" }, code =>
            Assert.False(string.IsNullOrWhiteSpace(Code(document, code)["id"]!.GetValue<string>())));
    }

    [Fact]
    public void CarretesWithoutFolderAreKeptUntouched()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Cajon001"));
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
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon001", "camara": "Cajon", "notas": "no renombrar" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon" }
              ],
              "papelera": []
            }
            """);

        AlmendrosSyncResult result = AlmendrosSync.SyncFromFolders(tmp.Root);

        JsonObject document = ReadData(tmp.Root);
        Assert.Equal("no renombrar", Code(document, "Cajon001")["notas"]!.GetValue<string>());
        Assert.Contains("Cajon05", result.CarretesWithoutFolder);
        Assert.DoesNotContain("Cajon001", result.CarretesWithoutFolder);
        Assert.Single(AlmendrosDocumentCarretes(document).OfType<JsonObject>(),
            carrete => (string?)carrete["codigo"] == "Cajon001");
    }

    [Fact]
    public void TheDailyBackupIsCreatedOnceAndKeepsTheStateBeforeTheFirstRewrite()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));
        string original = """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [],
              "papelera": []
            }
            """;
        WriteData(tmp.Root, original);

        AlmendrosSync.SyncFromFolders(tmp.Root);
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica002"));
        AlmendrosSync.SyncFromFolders(tmp.Root);

        string copies = Path.Combine(tmp.Root, "_argos", "almendros", "copias");
        string[] files = Directory.GetFiles(copies, "almendros-????-??-??.json");
        string copy = Assert.Single(files);
        Assert.Equal(original, File.ReadAllText(copy));
    }

    [Fact]
    public void WithoutDataFileItDoesNothing()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));

        AlmendrosSyncResult result = AlmendrosSync.SyncFromFolders(tmp.Root);

        Assert.False(result.Changed);
        Assert.Empty(result.AddedFolders);
        Assert.False(File.Exists(Path.Combine(tmp.Root, "_argos", "almendros", "almendros.json")));
    }

    private static void WriteData(string root, string json)
    {
        string directory = Path.Combine(root, "_argos", "almendros");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "almendros.json"), json);
    }

    private static JsonObject ReadData(string root) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(
            Path.Combine(root, "_argos", "almendros", "almendros.json")))!;

    private static JsonObject Code(JsonObject document, string code) =>
        AlmendrosDocumentCarretes(document).OfType<JsonObject>()
            .Single(carrete => (string?)carrete["codigo"] == code);

    private static JsonArray AlmendrosDocumentCarretes(JsonObject document) => (JsonArray)document["carretes"]!;
}
