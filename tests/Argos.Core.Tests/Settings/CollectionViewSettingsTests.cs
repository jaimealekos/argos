using System.Collections.Generic;
using System.IO;
using Argos.Core.Settings;
using Xunit;

namespace Argos.Core.Tests.Settings;

/// <summary>Tarea 117: ajustes por colección de ventana, divisores y última foto vista.</summary>
public class CollectionViewSettingsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _filePath;

    public CollectionViewSettingsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "argos-view-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _filePath = Path.Combine(_dir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void NewSettingsRememberTheViewAndTheLastPhotoByDefault()
    {
        var settings = new AppSettings();

        Assert.True(settings.RememberLayoutPerCollection);
        Assert.True(settings.ReopenLastPhotoPerCollection);
    }

    [Fact]
    public void SaveAndLoadPreserveTheCollectionViewAndLastPhoto()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        var entry = new CollectionEntry(path, "AlbumA", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc))
        {
            View = new CollectionView
            {
                Window = new WindowPlacement(10, 20, 800, 600, true),
                Dividers = new Dictionary<string, double>
                {
                    ["browser.treeWidth"] = 300,
                    ["browser.dataHeight"] = 0,
                },
            },
            LastPhotoRelPath = "1989.08.11 Playa/foto-2.jpg",
        };
        store.Save(new AppSettings { Collections = [entry] });

        CollectionEntry loaded = store.Load().Collections.Single();

        Assert.Equal(entry.View!.Window, loaded.View!.Window);
        Assert.Equal(300, loaded.View.Dividers["browser.treeWidth"]);
        Assert.Equal(0, loaded.View.Dividers["browser.dataHeight"]);
        Assert.Equal(entry.LastPhotoRelPath, loaded.LastPhotoRelPath);
    }

    [Fact]
    public void WithoutViewOrLastPhotoTheJsonDoesNotWriteThem()
    {
        var store = new AppSettingsStore(_filePath);
        store.Save(new AppSettings
        {
            Collections = [new CollectionEntry(Path.Combine(_dir, "Fotos", "AlbumA"), "AlbumA", DateTime.UtcNow)],
        });

        string json = File.ReadAllText(_filePath);

        Assert.DoesNotContain("\"view\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"lastPhotoRelPath\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SetCollectionViewAndLastPhotoKeepTheRestOfTheEntry()
    {
        var store = new AppSettingsStore(_filePath);
        var path = Path.Combine(_dir, "Fotos", "AlbumA");
        AppSettings settings = store.AddOrTouchCollection(new AppSettings(), path, "Nombre");
        DateTime opened = settings.Collections[0].LastOpenedUtc;

        settings = store.SetCollectionView(settings, path, new CollectionView
        {
            Dividers = new Dictionary<string, double> { ["map.width"] = 420 },
        });
        settings = store.SetCollectionLastPhoto(settings, path, "A/1.jpg");
        store.Save(settings);
        CollectionEntry loaded = store.Load().Collections.Single();

        Assert.Equal("Nombre", loaded.Name);
        Assert.Equal(opened, loaded.LastOpenedUtc);
        Assert.Equal(420, loaded.View!.Dividers["map.width"]);
        Assert.Equal("A/1.jpg", loaded.LastPhotoRelPath);
    }
}
