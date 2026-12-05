using System.IO;
using Argos.Core.Settings;
using Xunit;

namespace Argos.Core.Tests.Settings;

public class AppSettingsStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _filePath;

    public AppSettingsStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "argos-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _filePath = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void LoadWithoutFileReturnsDefaults()
    {
        var store = new AppSettingsStore(_filePath);

        var settings = store.Load();

        Assert.Empty(settings.Collections);
        Assert.Null(settings.LastCollectionPath);
        Assert.Equal(ThemeChoice.Dark, settings.Theme);
        Assert.True(settings.OrganizeMode);
        Assert.Null(settings.ExternalEditorPath);
        Assert.Null(settings.EnginePath);
        Assert.Null(settings.ModelsPath);
        Assert.Equal(180, settings.ThumbnailSize);
        Assert.Null(settings.Window);
    }

    [Fact]
    public void SaveAndLoadPreservesAllFields()
    {
        var store = new AppSettingsStore(_filePath);
        var original = new AppSettings
        {
            Collections = [new CollectionEntry(@"C:\Fotos\ROL-001", "ROL-001", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc))],
            LastCollectionPath = @"C:\Fotos\ROL-001",
            Theme = ThemeChoice.Light,
            OrganizeMode = false,
            ExternalEditorPath = @"C:\tools\editor.exe",
            EnginePath = @"C:\argos-engine.exe",
            ModelsPath = @"C:\models",
            ThumbnailSize = 250,
            Window = new WindowPlacement(10, 20, 800, 600, true),
        };

        store.Save(original);
        var loaded = store.Load();

        Assert.Equal(original.Collections, loaded.Collections);
        Assert.Equal(original.LastCollectionPath, loaded.LastCollectionPath);
        Assert.Equal(original.Theme, loaded.Theme);
        Assert.Equal(original.OrganizeMode, loaded.OrganizeMode);
        Assert.Equal(original.ExternalEditorPath, loaded.ExternalEditorPath);
        Assert.Equal(original.EnginePath, loaded.EnginePath);
        Assert.Equal(original.ModelsPath, loaded.ModelsPath);
        Assert.Equal(original.ThumbnailSize, loaded.ThumbnailSize);
        Assert.Equal(original.Window, loaded.Window);
    }

    [Fact]
    public void SaveLeavesFileAndNoTemp()
    {
        var store = new AppSettingsStore(_filePath);

        store.Save(new AppSettings { Theme = ThemeChoice.System });

        Assert.True(File.Exists(_filePath));
        Assert.False(File.Exists(_filePath + ".tmp"));
    }

    [Fact]
    public void SaveTwiceKeepsSecondContentThroughReplace()
    {
        var store = new AppSettingsStore(_filePath);

        store.Save(new AppSettings { Theme = ThemeChoice.Light });
        store.Save(new AppSettings { Theme = ThemeChoice.Dark });

        var loaded = store.Load();
        Assert.Equal(ThemeChoice.Dark, loaded.Theme);
    }

    [Fact]
    public void CorruptJsonReturnsDefaultsAndCreatesCorruptFile()
    {
        File.WriteAllText(_filePath, "{ esto no es json valido");
        var store = new AppSettingsStore(_filePath);

        var settings = store.Load();

        Assert.Empty(settings.Collections);
        Assert.Null(settings.LastCollectionPath);
        Assert.Equal(ThemeChoice.Dark, settings.Theme);
        Assert.True(settings.OrganizeMode);
        Assert.Equal(180, settings.ThumbnailSize);
        Assert.False(File.Exists(_filePath));
        Assert.Single(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    [Fact]
    public void CorruptJsonTwiceCreatesTwoDistinctCorruptFiles()
    {
        var store = new AppSettingsStore(_filePath);

        File.WriteAllText(_filePath, "{ no json");
        store.Load();
        File.WriteAllText(_filePath, "{ no json");
        store.Load();

        Assert.Equal(2, Directory.GetFiles(_dir, "settings.json.corrupt-*").Length);
    }

    [Fact]
    public void LoadClampsThumbnailSizeToRange()
    {
        var store = new AppSettingsStore(_filePath);

        File.WriteAllText(_filePath, "{\"thumbnailSize\": 1000}");
        Assert.Equal(400, store.Load().ThumbnailSize);

        File.WriteAllText(_filePath, "{\"thumbnailSize\": 10}");
        Assert.Equal(96, store.Load().ThumbnailSize);
    }

    [Fact]
    public void AddOrTouchSamePathDifferentCaseKeepsOneEntry()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "ROL-001");

        var settings = store.AddOrTouchCollection(new AppSettings(), path, null);
        var tocada = store.AddOrTouchCollection(settings, path.ToUpperInvariant(), null);

        Assert.Single(tocada.Collections);
        Assert.Equal(path, tocada.Collections[0].Path);
        Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(tocada.Collections[0].Path));
    }

    [Fact]
    public void AddOrTouchOfAnExistingCollectionKeepsItsPositionAndUpdatesItsData()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");

        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);
        var before = settings.Collections[1].LastOpenedUtc;
        settings = store.AddOrTouchCollection(settings, b, "Nuevo nombre");

        Assert.Equal(2, settings.Collections.Count);
        Assert.Equal(a, settings.Collections[0].Path);
        Assert.Equal(b, settings.Collections[1].Path);
        Assert.Equal("Nuevo nombre", settings.Collections[1].Name);
        Assert.True(settings.Collections[1].LastOpenedUtc >= before);
    }

    [Fact]
    public void AddOrTouchOfANewCollectionAppendsItAtTheEnd()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");

        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);

        Assert.Equal(2, settings.Collections.Count);
        Assert.Equal("AlbumA", settings.Collections[0].Name);
        Assert.Equal("AlbumB", settings.Collections[1].Name);
    }

    [Fact]
    public void AddOrTouchSetsLastOpenedUtcBetweenBeforeAndAfter()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "ROL-001");

        var before = DateTime.UtcNow;
        var settings = store.AddOrTouchCollection(new AppSettings(), path, null);
        var after = DateTime.UtcNow;

        var lastOpened = settings.Collections[0].LastOpenedUtc;
        Assert.True(lastOpened >= before, $"LastOpenedUtc {lastOpened:o} es anterior a {before:o}");
        Assert.True(lastOpened <= after, $"LastOpenedUtc {lastOpened:o} es posterior a {after:o}");
    }

    [Fact]
    public void AddOrTouchStoresNormalizedPathForNewEntry()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "..", "Fotos", "ROL-001");

        var settings = store.AddOrTouchCollection(new AppSettings(), path, null);

        Assert.Equal(Path.GetFullPath(path), settings.Collections[0].Path);
    }

    [Fact]
    public void RemoveCollectionRemovesEntryAndClearsLastCollectionPath()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "ROL-001");
        var settings = store.AddOrTouchCollection(new AppSettings(), path, null) with { LastCollectionPath = path };

        var resultado = store.RemoveCollection(settings, path.ToUpperInvariant());

        Assert.Empty(resultado.Collections);
        Assert.Null(resultado.LastCollectionPath);
    }

    [Fact]
    public void RemoveCollectionOfOtherPathKeepsEntry()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null) with { LastCollectionPath = a };
        settings = store.AddOrTouchCollection(settings, b, null);

        var resultado = store.RemoveCollection(settings, b);

        Assert.Single(resultado.Collections);
        Assert.Equal(a, resultado.Collections[0].Path);
        Assert.Equal(a, resultado.LastCollectionPath);
    }

    [Fact]
    public void AddOrTouchPreservesPendingNameWrite()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), path, null);
        settings = store.SetNamePendingWrite(settings, path, pending: true);

        var tocada = store.AddOrTouchCollection(settings, path, null);

        Assert.True(tocada.Collections[0].NamePendingWrite);
    }

    [Fact]
    public void FindAndResolveNameUseTheRegisteredEntryOrTheFolderName()
    {
        var store = new AppSettingsStore(_filePath);
        var registrada = Path.Combine(_dir, "Fotos", "AlbumA");
        var sinRegistrar = Path.Combine(_dir, "Fotos", "AlbumB");
        var settings = store.AddOrTouchCollection(new AppSettings(), registrada, "Nombre propio");

        Assert.Equal("Nombre propio", store.FindCollection(settings, registrada)!.Name);
        Assert.Equal("Nombre propio", store.ResolveName(settings, registrada));
        Assert.Null(store.FindCollection(settings, sinRegistrar));
        Assert.Equal("AlbumB", store.ResolveName(settings, sinRegistrar));
    }

    [Fact]
    public void RenameCollectionKeepsThePositionAndThePendingFlag()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);

        var renamed = store.RenameCollection(settings, a, "  Nuevo nombre  ", namePendingWrite: true);

        Assert.Equal(a, renamed.Collections[0].Path);
        Assert.Equal(b, renamed.Collections[1].Path);
        Assert.Equal("Nuevo nombre", renamed.Collections[0].Name);
        Assert.True(renamed.Collections[0].NamePendingWrite);
    }

    [Fact]
    public void MoveCollectionChangesThePositionAndKeepsTheEntryData()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");
        var c = Path.Combine(_dir, "Fotos", "AlbumC");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);
        settings = store.AddOrTouchCollection(settings, c, null);
        DateTime openedC = settings.Collections[2].LastOpenedUtc;

        var moved = store.MoveCollection(settings, c, 0);

        Assert.Equal(new[] { c, a, b }, moved.Collections.Select(entry => entry.Path));
        Assert.Equal(openedC, moved.Collections[0].LastOpenedUtc);
    }

    [Fact]
    public void MoveCollectionToALaterPositionWorks()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");
        var c = Path.Combine(_dir, "Fotos", "AlbumC");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);
        settings = store.AddOrTouchCollection(settings, c, null);

        var moved = store.MoveCollection(settings, a, 2);

        Assert.Equal(new[] { b, c, a }, moved.Collections.Select(entry => entry.Path));
    }

    [Fact]
    public void MoveCollectionToTheSamePositionKeepsTheSameInstance()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);

        var moved = store.MoveCollection(settings, a, 0);

        Assert.Same(settings, moved);
    }

    [Fact]
    public void MoveCollectionOfAnUnknownPathLeavesTheSettingsUntouched()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);

        var moved = store.MoveCollection(settings, Path.Combine(_dir, "Fotos", "Otra"), 0);

        Assert.Equal(new[] { a }, moved.Collections.Select(entry => entry.Path));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void MoveCollectionWithAnOutOfRangePositionThrows(int newIndex)
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);

        Assert.Throws<ArgumentOutOfRangeException>(() => store.MoveCollection(settings, a, newIndex));
    }

    [Fact]
    public void SaveAndLoadPreserveAnExistingOrder()
    {
        var store = new AppSettingsStore(_filePath);
        var a = Path.Combine(_dir, "Fotos", "AlbumA");
        var b = Path.Combine(_dir, "Fotos", "AlbumB");
        var c = Path.Combine(_dir, "Fotos", "AlbumC");
        var settings = store.AddOrTouchCollection(new AppSettings(), a, null);
        settings = store.AddOrTouchCollection(settings, b, null);
        settings = store.AddOrTouchCollection(settings, c, null);
        settings = store.MoveCollection(settings, c, 0);

        store.Save(settings);
        var loaded = store.Load();

        Assert.Equal(new[] { c, a, b }, loaded.Collections.Select(entry => entry.Path));
    }

    [Fact]
    public void SaveAndLoadPreservesPendingNameWrite()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), path, "Nombre");
        settings = store.SetNamePendingWrite(settings, path, pending: true);

        store.Save(settings);

        Assert.True(store.Load().Collections[0].NamePendingWrite);
    }

    [Fact]
    public void LoadWithoutReadOnlyFieldDefaultsToFalse()
    {
        var store = new AppSettingsStore(_filePath);
        File.WriteAllText(_filePath,
            "{\"collections\":[{\"path\":\"C:\\\\Fotos\\\\AlbumA\",\"name\":\"AlbumA\"," +
            "\"lastOpenedUtc\":\"2026-01-02T03:04:05Z\"}]}");

        var settings = store.Load();

        Assert.False(settings.Collections[0].ReadOnly);
    }

    [Fact]
    public void SetCollectionReadOnlyPersistsWithoutChangingTheEntry()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), path, "Nombre");
        DateTime opened = settings.Collections[0].LastOpenedUtc;

        settings = store.SetCollectionReadOnly(settings, path, readOnly: true);
        store.Save(settings);
        var loaded = store.Load();

        Assert.True(loaded.Collections[0].ReadOnly);
        Assert.Equal("Nombre", loaded.Collections[0].Name);
        Assert.Equal(opened, loaded.Collections[0].LastOpenedUtc);
    }

    [Fact]
    public void SetCollectionReadOnlyOfAnUnknownPathChangesNothing()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        var settings = store.AddOrTouchCollection(new AppSettings(), path, null);

        var same = store.SetCollectionReadOnly(settings, Path.Combine(_dir, "Fotos", "Otra"), true);

        Assert.Same(settings, same);
    }

    [Fact]
    public void DefaultPathIsSettingsJsonUnderAppDataArgos()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var relative = Path.Combine("Argos", "settings.json");

        Assert.StartsWith(appData, AppSettingsStore.DefaultPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(relative, AppSettingsStore.DefaultPath, StringComparison.OrdinalIgnoreCase);
    }
}
