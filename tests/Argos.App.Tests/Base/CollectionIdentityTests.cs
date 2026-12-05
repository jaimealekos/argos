using System.IO;
using System.Text.Json;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class CollectionIdentityTests
{
    [Fact]
    public void Rename_WritesTheNameIntoTheCollection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService { PromptResult = "Ana Lema Ruiz" };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Nombre local", DateTime.UtcNow) },
        });
        var home = new HomeViewModel(services);

        home.RenameCommand.Execute(home.Cards.Single());

        Assert.Equal("Ana Lema Ruiz", CollectionIdentity.ReadName(tmp.Root));
        Assert.Equal("Ana Lema Ruiz", services.Settings.Collections.Single().Name);
    }

    [Fact]
    public async Task Add_WithCollectionIdentity_TakesTheStoredName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Ana Lema Ruiz"));

        var dialogs = new FakeDialogService { FolderToReturn = tmp.Root };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var home = new HomeViewModel(services);

        await home.AddCommand.ExecuteAsync(null);

        Assert.Equal("Ana Lema Ruiz", services.Settings.Collections.Single().Name);
        Assert.Equal("Ana Lema Ruiz", home.Cards.Single().Name);
        services.CloseCollection();
    }

    [Fact]
    public async Task Shell_ShowsTheCollectionNameInsteadOfTheFolderName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Ana Lema Ruiz"));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        await services.OpenCollectionAsync(tmp.Root);

        Assert.Equal("Ana Lema Ruiz", shell.CollectionName);
        Assert.NotEqual(Path.GetFileName(tmp.Root), shell.CollectionName);
        services.CloseCollection();
    }

    [Fact]
    public async Task Shell_CollectionName_RefreshesWhenTheCollectionIsRenamed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);
        var notified = new List<string?>();
        shell.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        services.UpdateSettings(s => s with
        {
            Collections = s.Collections.Select(c => c with { Name = "Nombre nuevo" }).ToList(),
        });

        Assert.Equal("Nombre nuevo", shell.CollectionName);
        Assert.Contains(nameof(ShellViewModel.CollectionName), notified);
        services.CloseCollection();
    }

    [Fact]
    public async Task Open_WithStoredNameDifferentFromLocal_TakesTheStoredName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Nombre portable"));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Nombre local", DateTime.UtcNow) },
        });
        var shell = new ShellViewModel(services);

        await services.OpenCollectionAsync(tmp.Root);

        Assert.Equal("Nombre portable", services.Settings.Collections.Single().Name);
        Assert.Equal("Nombre portable", shell.CollectionName);
        services.CloseCollection();
    }

    [Fact]
    public async Task Rename_WhenTheExistingIdentityCannotBeWritten_WarnsAndDoesNotRevertOnOpen()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        Assert.True(CollectionIdentity.TryWriteName(tmp.Root, "Nombre viejo"));
        var dialogs = new FakeDialogService { PromptResult = "Nombre nuevo" };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Nombre viejo", DateTime.UtcNow) },
        });
        var home = new HomeViewModel(services);

        using (new FileStream(CollectionIdentity.FilePath(tmp.Root), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            home.RenameCommand.Execute(home.Cards.Single());

        Assert.Equal("Nombre nuevo", services.Settings.Collections.Single().Name);
        Assert.True(services.Settings.Collections.Single().NamePendingWrite);
        Assert.Contains("solo en este ordenador", dialogs.Errors.Single().Message);
        Assert.Equal("Nombre viejo", CollectionIdentity.ReadName(tmp.Root));

        await services.OpenCollectionAsync(tmp.Root);

        Assert.Equal("Nombre nuevo", CollectionIdentity.ReadName(tmp.Root));
        Assert.Equal("Nombre nuevo", services.Settings.Collections.Single().Name);
        Assert.False(services.Settings.Collections.Single().NamePendingWrite);
        services.CloseCollection();
    }

    [Fact]
    public void Rename_WithAnotherComputerHoldingTheLock_WritesOnlyTheLocalName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));
        var dialogs = new FakeDialogService { PromptResult = "Nombre nuevo" };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Nombre local", DateTime.UtcNow) },
        });
        var home = new HomeViewModel(services);

        home.RenameCommand.Execute(home.Cards.Single());

        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
        Assert.Equal("Nombre nuevo", services.Settings.Collections.Single().Name);
        Assert.True(services.Settings.Collections.Single().NamePendingWrite);
        Assert.Contains("solo en este ordenador", dialogs.Errors.Single().Message);
    }

    [Fact]
    public async Task Rename_WithTheCollectionOpenReadOnly_WritesOnlyTheLocalName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession.Open(tmp.Root))
        {
            // Crea argos.db para poder abrir después en solo lectura.
        }

        var dialogs = new FakeDialogService { PromptResult = "Nombre nuevo" };
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        services.OpenSession = path => CollectionSession.Open(path, new CollectionOpenOptions(ForceReadOnly: true));
        await services.OpenCollectionAsync(tmp.Root);
        Assert.True(services.Session!.ReadOnly);
        var home = new HomeViewModel(services);

        home.RenameCommand.Execute(home.Cards.Single());

        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
        Assert.Equal("Nombre nuevo", services.Settings.Collections.Single().Name);
        Assert.True(services.Settings.Collections.Single().NamePendingWrite);
        Assert.Contains("solo en este ordenador", dialogs.Errors.Single().Message);
        services.CloseCollection();
    }

    [Fact]
    public async Task Open_WhenTheIdentityCannotBeWritten_StillOpensWithTheLocalName()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        // Un directorio donde va el fichero: escribir collection.json falla sin tocar la colección.
        Directory.CreateDirectory(CollectionIdentity.FilePath(tmp.Root));
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);

        await services.OpenCollectionAsync(tmp.Root);

        Assert.NotNull(services.Session);
        Assert.Empty(dialogs.Errors);
        Assert.Equal(Path.GetFileName(tmp.Root), services.Settings.Collections.Single().Name);
        services.CloseCollection();
    }

    [Fact]
    public async Task Open_ReadOnly_DoesNotWriteTheIdentityFile()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession.Open(tmp.Root))
        {
            // Crea argos.db para poder abrir después en solo lectura.
        }

        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());

        await services.OpenCollectionAsync(tmp.Root);

        Assert.True(services.Session!.ReadOnly);
        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
        services.CloseCollection();
    }
}
