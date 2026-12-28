using System.IO;
using System.Threading;
using Argos.App.Common;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class HomeViewModelTests
{
    [Fact]
    public void Cards_ReflectSettingsAndMarkMissingFolders()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        string missing = Path.Combine(tmp.Root, "NoExiste");
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(missing, "Falta", DateTime.UtcNow),
                new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow),
            },
        });

        var home = new HomeViewModel(services);

        Assert.Equal(2, home.Cards.Count);
        CollectionCard missingCard = home.Cards.Single(c => c.Name == "Falta");
        Assert.False(missingCard.Available);
        Assert.True(home.Cards.Single(c => c.Name == "Buena").Available);
    }

    [Fact]
    public void ToggleReadOnlyCommand_PersistsTheSettingAndRefreshesTheCard()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        Assert.False(home.Cards.Single().ReadOnly);

        home.ToggleReadOnlyCommand.Execute(home.Cards.Single());

        Assert.True(services.Settings.Collections.Single().ReadOnly);
        Assert.True(home.Cards.Single().ReadOnly);

        home.ToggleReadOnlyCommand.Execute(home.Cards.Single());

        Assert.False(services.Settings.Collections.Single().ReadOnly);
        Assert.False(home.Cards.Single().ReadOnly);
    }

    [Fact]
    public void ChangeCover_OnAReadOnlyCard_WritesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/foto.jpg", width: 400, height: 300);
        var dialogs = new FakeDialogService
        {
            OpenFileToReturn = tmp.PathOf("Buena/foto.jpg"),
            CropToReturn = DefaultCrop(),
        };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) { ReadOnly = true } },
        });

        var home = new HomeViewModel(services);
        home.ChangeCoverCommand.Execute(home.Cards.Single());
        home.RemoveCoverCommand.Execute(home.Cards.Single());

        Assert.Empty(dialogs.CropRequests);
        Assert.False(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
    }

    [Fact]
    public void RemoveCommand_AfterConfirm_RemovesFromListWithoutDeletingFiles()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");
        string photoPath = tmp.PathOf("Buena/1.jpg");

        var dialogs = new FakeDialogService { ConfirmResult = true };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
            LastCollectionPath = tmp.Root,
        });

        var home = new HomeViewModel(services);
        CollectionCard card = home.Cards.Single();

        home.RemoveCommand.Execute(card);

        Assert.Empty(home.Cards);
        Assert.Empty(services.Settings.Collections);
        Assert.Null(services.Settings.LastCollectionPath);
        Assert.True(File.Exists(photoPath));
        Assert.Single(dialogs.Confirms);
    }

    [Fact]
    public async Task LoadPreviews_MutatesCardsOnInjectedDispatcher()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());

        int dispatcherThread = 0;
        int mutationThread = 0;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            try
            {
                dispatcherThread = Environment.CurrentManagedThreadId;
                var home = new HomeViewModel(services) { Dispatcher = dispatcher };
                home.Cards.CollectionChanged += (_, _) => mutationThread = Environment.CurrentManagedThreadId;

                services.UpdateSettings(s => s with
                {
                    Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
                });

                bool loaded = StaPump.PumpUntil(dispatcher,
                    () => home.Cards.Count == 1 && home.Cards[0].PhotoCount is not null,
                    TimeSpan.FromSeconds(20));
                Assert.True(loaded, "no se cargaron el número de fotos ni las portadas");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, TimeSpan.FromSeconds(30));

        Assert.Null(failure);
        Assert.Equal(dispatcherThread, mutationThread);
    }

    [Fact]
    public void Card_WithSeededLocalCache_HasCountAndFourCoversRightAfterConstruction()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        byte[][] covers = Enumerable.Range(0, 4).Select(i => SyntheticJpeg.Encode(20 + i, 10)).ToArray();
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(13620, covers));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);

        CollectionCard card = home.Cards.Single();
        Assert.Equal(13620, card.PhotoCount);
        Assert.Equal(4, card.Covers.Count);
        Assert.True(card.Covers.All(cover => cover.IsFrozen));
    }

    [Fact]
    public async Task LoadPreviews_WhenCountChanged_ReplacesCardAndRewritesLocalCache()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(999, Array.Empty<byte[]>()));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);

        Assert.Equal(1, home.Cards.Single().PhotoCount);
        Assert.Equal(1, cache.Cache.ReadHomePreview(tmp.Root)!.PhotoCount);
    }

    [Fact]
    public async Task LoadPreviews_WhenNothingChanged_DoesNotReplaceTheCard()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });
        var home = new HomeViewModel(services);
        Assert.Equal(1, cache.Cache.ReadHomePreview(tmp.Root)!.PhotoCount);

        var replaced = 0;
        home.Cards.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Replace)
                replaced++;
        };
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Renombrada", DateTime.UtcNow) },
        });

        Assert.Equal("Renombrada", home.Cards.Single().Name);
        Assert.Equal(1, home.Cards.Single().PhotoCount);
        Assert.Equal(0, replaced);
    }

    [Fact]
    public void Card_WithCorruptCoverInLocalCache_StillBuildsWithoutPreview()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(5, new[] { new byte[] { 1, 2, 3 } }));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);

        CollectionCard card = home.Cards.Single();
        Assert.Null(card.PhotoCount);
        Assert.Empty(card.Covers);
    }

    [Fact]
    public void RemoveCommand_WhenCancelled_KeepsCard()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");

        var dialogs = new FakeDialogService { ConfirmResult = false };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        home.RemoveCommand.Execute(home.Cards.Single());

        Assert.Single(home.Cards);
    }

    [Fact]
    public void ChangeCover_SavesCropAndCardShowsTheCustomCover()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/foto.jpg", width: 400, height: 300);
        byte[] mosaic = SyntheticJpeg.Encode(30, 20);
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(1, new[] { mosaic }));

        var dialogs = new FakeDialogService
        {
            OpenFileToReturn = tmp.PathOf("Buena/foto.jpg"),
            CropToReturn = DefaultCrop(),
        };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs, localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        CollectionCard card = home.Cards.Single();
        Assert.False(card.HasCustomCover);
        Assert.Single(card.Covers);

        home.ChangeCoverCommand.Execute(card);

        Assert.True(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.True(File.Exists(CollectionCover.CropPath(tmp.Root)));
        CollectionCard updated = home.Cards.Single();
        Assert.True(updated.HasCustomCover);
        Assert.NotNull(updated.CustomCover);
        Assert.Single(updated.Covers);
        Assert.Equal(tmp.Root, dialogs.OpenFileInitialDirectory);
        Assert.Single(dialogs.CropRequests);
        Assert.Null(dialogs.CropRequests[0].Initial);
        Assert.Equal(1.6, dialogs.CropRequests[0].Aspect, 3);

        HomePreview? cached = cache.Cache.ReadHomePreview(tmp.Root);
        Assert.NotNull(cached);
        Assert.NotNull(cached!.CustomCoverJpeg);
        Assert.Single(cached.CoverJpegs);
        Assert.Equal(mosaic, cached.CoverJpegs[0]);
    }

    [Fact]
    public void ChangeCover_WhenTheSamePhotoIsChosen_ReopensWithTheSavedFraming()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        string photo = tmp.PathOf("Buena/foto.jpg");
        tmp.WriteJpeg("Buena/foto.jpg", width: 400, height: 300);
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(1, new[] { SyntheticJpeg.Encode(30, 20) }));

        var dialogs = new FakeDialogService { OpenFileToReturn = photo, CropToReturn = DefaultCrop() };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs, localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        home.ChangeCoverCommand.Execute(home.Cards.Single());
        home.ChangeCoverCommand.Execute(home.Cards.Single());

        Assert.Equal(2, dialogs.CropRequests.Count);
        Assert.Equal(Path.GetDirectoryName(photo), dialogs.OpenFileInitialDirectory);
        CoverCrop? initial = dialogs.CropRequests[1].Initial;
        Assert.NotNull(initial);
        Assert.Equal(DefaultCrop().X, initial!.Value.X, 5);
        Assert.Equal(DefaultCrop().Y, initial.Value.Y, 5);
        Assert.Equal(DefaultCrop().Width, initial.Value.Width, 5);
        Assert.Equal(DefaultCrop().Height, initial.Value.Height, 5);
    }

    [Fact]
    public void ChangeCover_WithAPhotoOutsideTheCollection_ShowsErrorAndSavesNothing()
    {
        using var tmp = new TempCollection();
        using var other = new TempCollection();
        tmp.WriteJpeg("Buena/1.jpg");
        other.WriteJpeg("otra.jpg");
        var dialogs = new FakeDialogService
        {
            OpenFileToReturn = other.PathOf("otra.jpg"),
            CropToReturn = DefaultCrop(),
        };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        home.ChangeCoverCommand.Execute(home.Cards.Single());

        Assert.Single(dialogs.Errors);
        Assert.Empty(dialogs.CropRequests);
        Assert.False(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.False(home.Cards.Single().HasCustomCover);
    }

    [Fact]
    public void ChangeCover_WhenTheCropDialogIsCancelled_WritesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("Buena/foto.jpg", width: 400, height: 300);
        var dialogs = new FakeDialogService
        {
            OpenFileToReturn = tmp.PathOf("Buena/foto.jpg"),
            CropToReturn = null,
        };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        home.ChangeCoverCommand.Execute(home.Cards.Single());

        Assert.False(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
        Assert.False(home.Cards.Single().HasCustomCover);
    }

    [Fact]
    public void RemoveCover_DeletesTheFilesAndReturnsToTheMosaic()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/foto.jpg", width: 400, height: 300);
        byte[] mosaic = SyntheticJpeg.Encode(30, 20);
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(1, new[] { mosaic }));

        var dialogs = new FakeDialogService
        {
            OpenFileToReturn = tmp.PathOf("Buena/foto.jpg"),
            CropToReturn = DefaultCrop(),
        };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs, localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);
        home.ChangeCoverCommand.Execute(home.Cards.Single());
        Assert.True(home.Cards.Single().HasCustomCover);

        home.RemoveCoverCommand.Execute(home.Cards.Single());

        Assert.False(File.Exists(CollectionCover.CoverPath(tmp.Root)));
        Assert.False(File.Exists(CollectionCover.CropPath(tmp.Root)));
        CollectionCard card = home.Cards.Single();
        Assert.False(card.HasCustomCover);
        Assert.Single(card.Covers);
        Assert.Null(cache.Cache.ReadHomePreview(tmp.Root)!.CustomCoverJpeg);
    }

    [Fact]
    public void Card_WithoutLocalCache_ShowsTheCoverStoredInTheCollection()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        byte[] cover = SyntheticJpeg.Encode(40, 24);
        File.WriteAllBytes(CollectionCover.CoverPath(tmp.Root), cover);
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);

        Assert.True(home.Cards.Single().HasCustomCover);
        Assert.Equal(cover, cache.Cache.ReadHomePreview(tmp.Root)!.CustomCoverJpeg);
    }

    [Fact]
    public void Card_WithStaleCoverInLocalCache_ShowsTheCoverStoredInTheCollection()
    {
        using var tmp = new TempCollection();
        using var cache = new TempLocalCache();
        tmp.WriteJpeg("Buena/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        cache.Cache.WriteHomePreview(tmp.Root, new HomePreview(5, Array.Empty<byte[]>(), SyntheticJpeg.Encode(10, 8)));
        byte[] cover = SyntheticJpeg.Encode(40, 24);
        File.WriteAllBytes(CollectionCover.CoverPath(tmp.Root), cover);
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) },
        });

        var home = new HomeViewModel(services);

        Assert.True(home.Cards.Single().HasCustomCover);
        Assert.Equal(cover, cache.Cache.ReadHomePreview(tmp.Root)!.CustomCoverJpeg);
    }

    private static CoverCrop DefaultCrop() => new(0, 0.083333, 1, 0.8333333);

    private sealed class TempLocalCache : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "argos-home-cache-" + Guid.NewGuid().ToString("N"));

        public TempLocalCache()
        {
            Cache = new LocalCache(_root);
        }

        public LocalCache Cache { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
