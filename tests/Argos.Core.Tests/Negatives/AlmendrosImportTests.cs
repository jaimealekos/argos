using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Argos.Core.Negatives;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Tarea 116: importar la base de Almendros sin tocar el origen y ajustar códigos a carpetas.</summary>
public class AlmendrosImportTests
{
    [Fact]
    public void ItRenamesNumberedCodesAndLeavesCodesWithoutFolder()
    {
        using var tmp = new TempDir();
        CreateFolder(tmp.Root, "4en1-001");
        CreateFolder(tmp.Root, "Cajon001");
        CreateFolder(tmp.Root, "Hasel001");
        CreateFolder(tmp.Root, "Hasel003");
        CreateFolder(tmp.Root, "Yashica001");
        CreateFolder(tmp.Root, "Yashica002");

        using var sourceDir = new TempDir();
        string source = WriteSource(sourceDir.Root);
        byte[] before = File.ReadAllBytes(source);
        string hashBefore = Convert.ToHexString(SHA256.HashData(before));

        AlmendrosImportResult result = AlmendrosImport.Import(source, tmp.Root);

        Assert.Equal(hashBefore, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))));

        Assert.Contains(result.Renamed, rename =>
            rename.OldCode == "Cajon01" && rename.NewCode == "Cajon001");
        Assert.Contains(result.Renamed, rename =>
            rename.OldCode == "Hasel01" && rename.NewCode == "Hasel001");
        Assert.Contains(result.Renamed, rename =>
            rename.OldCode == "Yashica01" && rename.NewCode == "Yashica001");
        Assert.DoesNotContain(result.Renamed, rename => rename.OldCode == "4en1-001");
        Assert.Equal(new[] { "Cajon05" }, result.CarretesWithoutFolder.ToArray());
        Assert.Equal(new[] { "Hasel003", "Yashica002" }, result.AddedFolders.OrderBy(x => x).ToArray());

        JsonObject document = ReadData(tmp.Root);
        Assert.Equal("1.0", document["porVersion"]!.GetValue<string>());
        Assert.Equal(2, document["version"]!.GetValue<int>());

        JsonObject cajon = Code(document, "Cajon001");
        Assert.Equal("Cajon", cajon["camara"]!.GetValue<string>());
        Assert.Single(Carretes(document).OfType<JsonObject>(),
            carrete => (string?)carrete["codigo"] == "Cajon001");

        Assert.Equal("Hasel", Code(document, "Hasel003")["camara"]!.GetValue<string>());
        Assert.Equal("Yashica", Code(document, "Yashica002")["camara"]!.GetValue<string>());
        Assert.Equal("4en1", Code(document, "4en1-001")["camara"]!.GetValue<string>());
    }

    [Fact]
    public void ItRejectsAnUnreadableSourceWithoutCreatingData()
    {
        using var tmp = new TempDir();
        string source = Path.Combine(tmp.Root, "malo.json");
        File.WriteAllText(source, "{ no es json");

        AlmendrosDataException error = Assert.Throws<AlmendrosDataException>(
            () => AlmendrosImport.Import(source, tmp.Root));

        Assert.Contains("no es un JSON válido", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(tmp.Root, "_argos", "almendros", "almendros.json")));
    }

    [Fact]
    public void AnUnreadableSourceExplainsWhatFailed()
    {
        using var tmp = new TempDir();
        string source = Path.Combine(tmp.Root, "bloqueado.json");
        File.WriteAllText(source, "{\"app\":\"almendros\",\"version\":2,\"carretes\":[]}");
        using var locked = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);

        AlmendrosDataException error = Assert.Throws<AlmendrosDataException>(
            () => AlmendrosImport.Import(source, tmp.Root));

        Assert.Contains("No puedo leer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoCodesAreNeverRenamedToTheSameFolder()
    {
        using var tmp = new TempDir();
        CreateFolder(tmp.Root, "Yashica001");
        string source = Path.Combine(tmp.Root, "origen.json");
        File.WriteAllText(source, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica01", "camara": "Yashica" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica1", "camara": "Yashica" }
              ],
              "papelera": []
            }
            """);

        AlmendrosImportResult result = AlmendrosImport.Import(source, tmp.Root);

        Assert.Single(result.Renamed);
        JsonObject document = ReadData(tmp.Root);
        Assert.Single(Carretes(document).OfType<JsonObject>(),
            carrete => (string?)carrete["codigo"] == "Yashica001");
    }

    private static void CreateFolder(string root, string name) =>
        Directory.CreateDirectory(Path.Combine(root, name));

    private static string WriteSource(string root)
    {
        string path = Path.Combine(root, "origen", "almendros.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {
              "app": "almendros",
              "version": 2,
              "porVersion": "1.0",
              "actualizado": "2026-11-19T10:00:00.000Z",
              "ajustes": { "flujo": "lab" },
              "camaras": [ "4en1", "Cajon", "Hasel", "Yashica" ],
              "camarasMod": {},
              "carretes": [
                { "id": "r1", "mod": "2026-11-19T10:00:00.000Z", "codigo": "4en1-001", "camara": "4en1", "notas": "coincide" },
                { "id": "r2", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon01", "camara": "Cajon" },
                { "id": "r3", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Hasel01", "camara": "Hasel" },
                { "id": "r4", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Yashica01", "camara": "Yashica" },
                { "id": "r5", "mod": "2026-11-19T10:00:00.000Z", "codigo": "Cajon05", "camara": "Cajon" }
              ],
              "papelera": []
            }
            """);
        return path;
    }

    private static JsonObject ReadData(string root) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(
            Path.Combine(root, "_argos", "almendros", "almendros.json")))!;

    private static JsonObject Code(JsonObject document, string code) =>
        Carretes(document).OfType<JsonObject>()
            .Single(carrete => (string?)carrete["codigo"] == code);

    private static JsonArray Carretes(JsonObject document) => (JsonArray)document["carretes"]!;
}
