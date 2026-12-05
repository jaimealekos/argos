using System.IO;
using System.Threading;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Negatives;

/// <summary>Tarea 116: alta y cambio de la marca de negativos, también con solo lectura forzada.</summary>
public class NegativesCollectionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task TogglingNegatives_WritesCollectionJsonEvenWhenReadOnly()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession.Open(tmp.Root))
        {
            // Crea argos.db para poder abrir después en solo lectura.
        }

        var dialogs = new FakeDialogService();
        var services = Services(tmp, readOnly: true, dialogs);
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        var home = new HomeViewModel(services);

        home.ToggleNegativesCommand.Execute(home.Cards.Single());

        Assert.True(CollectionIdentity.ReadNegatives(tmp.Root));
        Assert.True(shell.IsNegativesCollection);
        Assert.Empty(dialogs.Errors);

        home.ToggleNegativesCommand.Execute(home.Cards.Single());

        Assert.False(CollectionIdentity.ReadNegatives(tmp.Root));
        Assert.False(shell.IsNegativesCollection);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task AddingACollectionAsNegatives_SavesTheFlagInTheCollection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService { FolderToReturn = tmp.Root, NegativesToReturn = true };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var shell = new ShellViewModel(services);
        var home = new HomeViewModel(services);

        await home.AddCommand.ExecuteAsync(null);

        Assert.True(CollectionIdentity.ReadNegatives(tmp.Root));
        Assert.True(shell.IsNegativesCollection);
        Assert.Contains(services.Settings.Collections, entry =>
            string.Equals(entry.Path, Path.GetFullPath(tmp.Root), StringComparison.OrdinalIgnoreCase));
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task CancellingTheAddDialog_DoesNotOpenTheCollection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService { FolderToReturn = tmp.Root, NegativesToReturn = null };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var home = new HomeViewModel(services);

        await home.AddCommand.ExecuteAsync(null);

        Assert.Null(services.Session);
        Assert.Empty(services.Settings.Collections);
        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
    }

    [Fact]
    public async Task TheTabIsOnlyShownInNegativesCollections()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        Assert.False(shell.IsNegativesCollection);

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        Assert.False(shell.IsNegativesCollection);

        services.UpdateSettings(s => s);
        Assert.False(shell.IsNegativesCollection);

        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, true));
        services.UpdateSettings(s => s);
        Assert.True(shell.IsNegativesCollection);

        // La propiedad está cacheada por sesión: no relee collection.json en cada evaluación.
        Assert.True(CollectionIdentity.TryWriteNegatives(tmp.Root, false));
        Assert.True(shell.IsNegativesCollection);

        services.UpdateSettings(s => s);
        Assert.False(shell.IsNegativesCollection);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    private static AppServices Services(TempCollection tmp, bool readOnly, FakeDialogService dialogs)
    {
        string missingEngine = Path.Combine(tmp.Root, "sin-motor.exe");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs,
            _ => new EngineClient(new EngineOptions(missingEngine, tmp.Root, Fake: true)));
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Película", DateTime.UtcNow) { ReadOnly = readOnly } },
            LastCollectionPath = tmp.Root,
        });
        return services;
    }
}
