using System.IO;
using System.Text.Json.Nodes;
using Argos.Core.Negatives;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Tarea 116: órdenes del puente de Almendros sobre una carpeta de datos temporal.</summary>
public class AlmendrosBridgeTests
{
    [Fact]
    public async Task FileOrders_ReadWriteListAndDeleteInsideTheDataFolder()
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));

        Assert.Equal(Path.GetFileName(tmp.Root), Value<string>(await bridge.InvokeAsync("nombre_carpeta", null)));

        await bridge.InvokeAsync("escribe_texto", Args("relativa", "sub/a.txt", "texto", "café, «comillas»"));
        await bridge.InvokeAsync("escribe_texto", Args("relativa", "sub/z.txt", "texto", "zeta"));
        await bridge.InvokeAsync("escribe_texto", Args("relativa", "sub/m.txt", "texto", "eme"));

        Assert.True(Value<bool>(await bridge.InvokeAsync("existe", Args("relativa", "sub/a.txt"))));
        Assert.False(Value<bool>(await bridge.InvokeAsync("existe", Args("relativa", "sub/no.txt"))));
        Assert.Equal("café, «comillas»", Value<string>(await bridge.InvokeAsync("lee_texto", Args("relativa", "sub/a.txt"))));

        var listed = Assert.IsType<JsonArray>(await bridge.InvokeAsync("lista_carpeta", Args("relativa", "sub")));
        Assert.Equal(new[] { "a.txt", "m.txt", "z.txt" }, listed.Select(node => (string)node!).ToArray());

        await bridge.InvokeAsync("borra_archivo", Args("relativa", "sub/a.txt"));
        Assert.False(Value<bool>(await bridge.InvokeAsync("existe", Args("relativa", "sub/a.txt"))));
        Assert.Empty(Directory.GetFiles(tmp.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void WritesAtomicallyWithoutLeavingATemporaryFile()
    {
        using var tmp = new TempDir();
        var store = new AlmendrosStore(tmp.Root);

        store.WriteText("datos/almendros.json", "primero");
        store.WriteText("datos/almendros.json", "segundo");

        Assert.Equal("segundo", store.ReadText("datos/almendros.json"));
        byte[] bytes = File.ReadAllBytes(Path.Combine(tmp.Root, "datos", "almendros.json"));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "El puente no debe escribir el BOM de UTF-8.");
        Assert.Empty(Directory.GetFiles(tmp.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void ResolvedPathsAlwaysStayUnderTheDataFolder()
    {
        using var tmp = new TempDir();
        var store = new AlmendrosStore(tmp.Root);

        string resolved = store.Resolve("sub/carpeta/archivo.txt");
        string prefix = Path.GetFullPath(tmp.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        Assert.StartsWith(prefix, Path.GetFullPath(resolved), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DeletingAMissingFileFailsLikeRemoveFile()
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));

        AlmendrosStoreException error = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => bridge.InvokeAsync("borra_archivo", Args("relativa", "no_existe.txt")));

        Assert.Contains("no existe", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BridgeWritesAndFolderSyncShareTheSameLock()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Yashica001"));
        string dataDirectory = Path.Combine(tmp.Root, "_argos", "almendros");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, "almendros.json"),
            "{\"app\":\"almendros\",\"version\":2,\"carretes\":[],\"camaras\":[],\"camarasMod\":{},\"papelera\":[]}");

        var bridge = new AlmendrosBridge(new AlmendrosStore(dataDirectory));
        Task[] writes = Enumerable.Range(0, 24)
            .Select(index => Task.Run(() => bridge.InvokeAsync("escribe_texto", Args(
                "relativa", "almendros.json",
                "texto", $"{{\"app\":\"almendros\",\"version\":2,\"actualizado\":\"2026-11-19T10:00:{index:00}.000Z\",\"carretes\":[],\"camaras\":[],\"camarasMod\":{{}},\"papelera\":[]}}"))))
            .ToArray();

        await Task.WhenAll(writes.Append(Task.Run(() => AlmendrosSync.SyncFromFolders(tmp.Root))));

        Assert.NotNull(JsonNode.Parse(File.ReadAllText(Path.Combine(dataDirectory, "almendros.json"))));
        Assert.Empty(Directory.GetFiles(dataDirectory, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../fuera.txt")]
    [InlineData("a/../b.txt")]
    [InlineData("/absoluta.txt")]
    [InlineData("C:/absoluta.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("a//b.txt")]
    [InlineData("a/./b.txt")]
    [InlineData("")]
    public async Task ItRejectsPathsThatLeaveTheDataFolder(string relative)
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));

        await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => bridge.InvokeAsync("existe", Args("relativa", relative)));
    }

    [Fact]
    public void OnlyHttpAndHttpsLinksAreAllowed()
    {
        Assert.True(AlmendrosBridge.IsAllowedLink("https://example.com/a"));
        Assert.True(AlmendrosBridge.IsAllowedLink("http://example.com"));
        Assert.False(AlmendrosBridge.IsAllowedLink("file:///C:/Windows/notepad.exe"));
        Assert.False(AlmendrosBridge.IsAllowedLink("javascript:alert(1)"));
        Assert.False(AlmendrosBridge.IsAllowedLink("no es una url"));

        Assert.Throws<AlmendrosStoreException>(() => AlmendrosBridge.EnsureAllowedLink("ftp://example.com"));
    }

    [Fact]
    public async Task UnknownOrdersFailWithAnExplicitMessage()
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));

        AlmendrosStoreException error = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => bridge.InvokeAsync("borra_carpeta", Args("relativa", "x")));

        Assert.Contains("no existe", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArgosOrdersAreDelegatedToTheHostCommand()
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));
        var seen = new List<(string Command, JsonObject? Arguments)>();
        bridge.HostCommand = (command, arguments) =>
        {
            seen.Add((command, arguments));
            return Task.FromResult<JsonNode?>(JsonValue.Create("vale"));
        };

        JsonNode? result = await bridge.InvokeAsync("argos_enlaces", Args("carpeta", "Yashica001"));

        Assert.Equal("vale", Value<string>(result));
        (string command, JsonObject? arguments) = Assert.Single(seen);
        Assert.Equal("argos_enlaces", command);
        Assert.Equal("Yashica001", (string?)arguments!["carpeta"]);
    }

    [Fact]
    public async Task ArgosOrdersWithoutAHostFailAsUnknownOrders()
    {
        using var tmp = new TempDir();
        var bridge = new AlmendrosBridge(new AlmendrosStore(tmp.Root));

        AlmendrosStoreException error = await Assert.ThrowsAsync<AlmendrosStoreException>(
            () => bridge.InvokeAsync("argos_x", null));

        Assert.Contains("no existe", error.Message, StringComparison.Ordinal);
    }

    private static JsonObject Args(params string[] pairs)
    {
        var args = new JsonObject();
        for (int i = 0; i + 1 < pairs.Length; i += 2)
            args[pairs[i]] = pairs[i + 1];
        return args;
    }

    private static T Value<T>(JsonNode? node) => node!.GetValue<T>();
}
