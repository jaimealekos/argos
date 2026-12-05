using System.IO;
using System.Threading;
using Argos.App.Common;
using Argos.App.Home;
using Argos.App.Settings;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

/// <summary>Tarea 103: «Solo lectura» por colección en la portada.</summary>
public class ReadOnlyCollectionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task OpenCollection_WithTheReadOnlySetting_OpensReadOnlyWithoutLockOrScan()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        // Una foto nueva después de cerrar: en solo lectura no debe aparecer (no hay escaneo).
        tmp.WriteJpeg("A/2.jpg");

        var services = Services(tmp, readOnly: true);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.NotNull(services.Session);
        Assert.True(services.Session!.ReadOnly);
        Assert.Equal(AppServices.ReadOnlyBySettingReason, services.Session.ReadOnlyReason);
        Assert.False(File.Exists(LockPath(tmp)));
        Assert.Equal(1, services.Session.Db.Catalog.CountPhotos());
        Assert.Null(services.CurrentScan);

        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollection_WithoutTheSetting_KeepsWritingAndScanningAsToday()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var services = Services(tmp, readOnly: false);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.NotNull(services.Session);
        Assert.False(services.Session!.ReadOnly);
        Assert.Null(services.Session.ReadOnlyReason);
        Assert.True(File.Exists(LockPath(tmp)));
        Assert.Equal(1, services.Session.Db.Catalog.CountPhotos());

        await services.CloseCollectionAsync().WaitAsync(Timeout);
        Assert.False(File.Exists(LockPath(tmp)));
    }

    [Fact]
    public async Task OpenCollection_AfterTogglingTheSetting_InvalidatesThePrefetchedSession()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        var services = Services(tmp, readOnly: false);
        services.StartPrefetch(tmp.Root);
        Assert.True(SpinWait.SpinUntil(() => File.Exists(LockPath(tmp)), Timeout),
            "la apertura por adelantado no llegó a tomar el bloqueo");

        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) { ReadOnly = true } },
        });

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.True(services.Session!.ReadOnly);
        Assert.Equal(AppServices.ReadOnlyBySettingReason, services.Session.ReadOnlyReason);
        Assert.False(File.Exists(LockPath(tmp)));
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public void RenameCollection_WhenReadOnly_DoesNotWriteCollectionJson()
    {
        using var tmp = new TempCollection();
        var services = Services(tmp, readOnly: true);

        AppServices.CollectionNameSave save = services.RenameCollection(tmp.Root, "Nuevo nombre");

        Assert.False(save.SavedInCollection);
        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
        CollectionEntry entry = services.Settings.Collections.Single();
        Assert.Equal("Nuevo nombre", entry.Name);
        Assert.True(entry.ReadOnly);
        Assert.True(entry.NamePendingWrite);
    }

    [Fact]
    public async Task Settings_RestoreBackupInReadOnly_IsDisabledAndDoesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        Assert.NotEmpty(CollectionProbe.ListBackups(tmp.Root));

        var dialogs = new FakeDialogService();
        var services = Services(tmp, readOnly: true, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        var viewModel = new SettingsViewModel(services);

        Assert.False(viewModel.RestoreBackupCommand.CanExecute(null));
        await viewModel.RestoreBackupCommand.ExecuteAsync(null);

        Assert.Empty(dialogs.Confirms);
        Assert.True(services.Session!.ReadOnly);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenDamagedCollectionWithoutTheSetting_OffersToRestore()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        Assert.NotEmpty(CollectionProbe.ListBackups(tmp.Root));
        CorruptSecondHalf(Path.Combine(tmp.ArgosDir, "argos.db"));

        var dialogs = new FakeDialogService { ConfirmResult = false };
        var services = Services(tmp, readOnly: false, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Contains(dialogs.Confirms,
            confirm => confirm.Title.Contains("dañada", StringComparison.OrdinalIgnoreCase));
        Assert.True(services.Session!.ReadOnly);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task OpenCollectionReadOnlyWithoutArgosData_ShowsActionableError()
    {
        using var tmp = new TempCollection();
        var dialogs = new FakeDialogService();
        var services = Services(tmp, readOnly: true, dialogs);

        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        Assert.Null(services.Session);
        Assert.Contains(dialogs.Errors, error =>
            error.Message.Contains("no tiene datos de Argos", StringComparison.Ordinal) &&
            error.Message.Contains("Solo lectura", StringComparison.Ordinal));
        Assert.False(Directory.Exists(tmp.ArgosDir));
    }

    [Fact]
    public async Task Settings_IgnoredFoldersInReadOnly_AreDisabled()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        var services = Services(tmp, readOnly: true);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        var viewModel = new SettingsViewModel(services);

        Assert.False(viewModel.IgnoredFoldersEnabled);
        Assert.False(viewModel.AddIgnoredFolderCommand.CanExecute(null));
        Assert.False(viewModel.RemoveIgnoredFolderCommand.CanExecute("Cualquiera"));

        viewModel.AddIgnoredFolderCommand.Execute(null);
        Assert.Empty(viewModel.IgnoredFolders);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task RenameCollection_WhenReadOnly_ShowsAToastAndSavesLocally()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        var dialogs = new FakeDialogService { PromptResult = "Nuevo nombre" };
        var services = Services(tmp, readOnly: true, dialogs);
        var home = new HomeViewModel(services);

        home.RenameCommand.Execute(home.Cards.Single());

        Assert.Empty(dialogs.Errors);
        Assert.Single(dialogs.Toasts);
        CollectionEntry entry = services.Settings.Collections.Single();
        Assert.Equal("Nuevo nombre", entry.Name);
        Assert.True(entry.NamePendingWrite);
        Assert.False(File.Exists(CollectionIdentity.FilePath(tmp.Root)));
    }

    [Fact]
    public async Task ToggleReadOnly_InvalidatesAWritablePrefetchedSession()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        using (CollectionSession session = CollectionSession.Open(tmp.Root))
            await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);

        var services = Services(tmp, readOnly: false);
        var home = new HomeViewModel(services);
        services.StartPrefetch(tmp.Root);
        Assert.True(SpinWait.SpinUntil(() => File.Exists(LockPath(tmp)), Timeout),
            "la apertura por adelantado no llegó a tomar el bloqueo");

        home.ToggleReadOnlyCommand.Execute(home.Cards.Single());

        Assert.True(SpinWait.SpinUntil(() => !File.Exists(LockPath(tmp)), Timeout),
            "la sesión abierta para escritura no se liberó al marcar Solo lectura");
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        Assert.True(services.Session!.ReadOnly);
        Assert.Equal(AppServices.ReadOnlyBySettingReason, services.Session.ReadOnlyReason);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    private static void CorruptSecondHalf(string dbPath)
    {
        long size = new FileInfo(dbPath).Length;
        long start = size / 2;
        byte[] junk = new byte[size - start];
        Array.Fill(junk, (byte)0xFF);
        using var stream = new FileStream(dbPath, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Seek(start, SeekOrigin.Begin);
        stream.Write(junk);
    }

    private static AppServices Services(TempCollection tmp, bool readOnly, FakeDialogService? dialogs = null)
    {
        FakeDialogService fakeDialogs = dialogs ?? new FakeDialogService();
        string missingEngine = Path.Combine(tmp.Root, "sin-motor.exe");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), fakeDialogs,
            _ => new EngineClient(new EngineOptions(missingEngine, tmp.Root, Fake: true)));
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) { ReadOnly = readOnly } },
            LastCollectionPath = tmp.Root,
        });
        return services;
    }

    private static string LockPath(TempCollection tmp) => Path.Combine(tmp.ArgosDir, "argos.lock");
}
