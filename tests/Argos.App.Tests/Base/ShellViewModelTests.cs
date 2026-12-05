using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Argos.App.Shell;
using Argos.App.Tests.Shell;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class ShellViewModelTests
{
    [Fact]
    public async Task OpenCollection_NavigatesToBrowserAndScansThreePhotos()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        Assert.Equal(Screen.Home, shell.Current);

        await services.OpenCollectionAsync(tmp.Root);

        Assert.Equal(Screen.Browser, shell.Current);
        Assert.NotNull(services.Session);
        Assert.Equal(3, services.Session!.Db.Catalog.GetPhotos().Count);
        Assert.Equal(services.Session.RootPath, services.Settings.LastCollectionPath);

        services.CloseCollection();
    }

    [Fact]
    public async Task GoHome_WithCollectionOpen_ClosesSessionAndShowsHome()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);
        Assert.NotNull(services.Session);

        await shell.GoHomeCommand.ExecuteAsync(null);

        Assert.Null(services.Session);
        Assert.Equal(Screen.Home, shell.Current);
    }

    [Fact]
    public void GoHome_WithoutCollection_CannotExecute()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        Assert.False(shell.GoHomeCommand.CanExecute(null));
        Assert.Equal(Screen.Home, shell.Current);
    }

    [Fact]
    public async Task Undo_AfterSetRating_CanUndoAndTooltipMentionsStars()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);

        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.Session.Db.Catalog.SetRating(new[] { photoId }, 3);

        Assert.True(shell.UndoCommand.CanExecute(null));
        Assert.Contains("Estrellas", shell.UndoTooltip);

        shell.UndoCommand.Execute(null);

        Assert.Equal(0, services.Session.Db.Catalog.GetPhoto(photoId)!.Rating);
        // El aviso de deshacer ofrece volver a hacer, no deshacer otra vez.
        Assert.Contains(dialogs.ToastDetails, toast => toast.ActionText == "Rehacer");
        services.CloseCollection();
    }

    [Fact]
    public async Task Redo_AfterUndo_RestoresRating()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);

        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.Session.Db.Catalog.SetRating(new[] { photoId }, 4);

        shell.UndoCommand.Execute(null);
        Assert.True(shell.RedoCommand.CanExecute(null));

        shell.RedoCommand.Execute(null);

        Assert.Equal(4, services.Session.Db.Catalog.GetPhoto(photoId)!.Rating);
        services.CloseCollection();
    }

    [Fact]
    public async Task OpenCollection_MissingFolder_ShowsErrorAndStaysHome()
    {
        using var tmp = new TempCollection();
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        var shell = new ShellViewModel(services);

        await services.OpenCollectionAsync(Path.Combine(tmp.Root, "NoExiste"));

        Assert.Equal(Screen.Home, shell.Current);
        Assert.Null(services.Session);
        Assert.Single(dialogs.Errors);
    }

    [Fact]
    public async Task UndoChanged_FromBackgroundThread_NotifiesOnInjectedDispatcher()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;

        int dispatcherThread = 0;
        int notifiedThread = 0;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            try
            {
                dispatcherThread = Environment.CurrentManagedThreadId;
                services.Dispatcher = dispatcher;
                shell.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ShellViewModel.UndoTooltip))
                        notifiedThread = Environment.CurrentManagedThreadId;
                };

                var worker = new Thread(() =>
                {
                    try
                    {
                        services.Session!.Db.Catalog.SetRating(new[] { photoId }, 3);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                });
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();

                bool notified = StaPump.PumpUntil(dispatcher,
                    () => notifiedThread != 0 && !worker.IsAlive, TimeSpan.FromSeconds(5));
                Assert.True(notified, "OnUndoChanged no llegó al despachador inyectado");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, TimeSpan.FromSeconds(20));

        Assert.Null(failure);
        Assert.Equal(dispatcherThread, notifiedThread);
        services.Dispatcher = null;
        services.CloseCollection();
    }

    [Fact]
    public void OrganizeModeFalse_DisablesFacesNavigation()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        services.UpdateSettings(s => s with { OrganizeMode = false });

        var shell = new ShellViewModel(services);

        Assert.False(shell.OrganizeMode);
        Assert.False(shell.NavigateCommand.CanExecute(Screen.Faces));
        Assert.True(shell.NavigateCommand.CanExecute(Screen.Browser));
    }

    [Fact]
    public void ScanProgress_ShowsSearchingThenReadingAndFraction()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        services.SetScanProgressForTest(new ScanProgress(100, 0, null));
        Assert.Equal("Buscando fotos · 100 vistas", shell.StatusText);
        Assert.Equal(0d, shell.StatusProgress);

        services.SetScanProgressForTest(new ScanProgress(100, 40, null));
        Assert.Equal("Leyendo fotos · 40 de 100", shell.StatusText);
        Assert.Equal(0.4, shell.StatusProgress);

        services.SetScanProgressForTest(null);
        Assert.Null(shell.StatusText);
        Assert.Null(shell.StatusProgress);
    }

    [Fact]
    public async Task JobProgress_UpdatesStatusTextAndProgressWithNotifications()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);

        await using var engine = new EngineClient(new EngineOptions("fake-engine", string.Empty));
        var job = new AnalysisJob(services.Session!, engine);
        services.CurrentJob = job;

        var notified = new HashSet<string>();
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                notified.Add(e.PropertyName);
        };

        var progress = new AnalysisProgress(100, 25, 0, 0, 3, TimeSpan.FromSeconds(5),
            TimeSpan.FromMinutes(10), null);
        SetJobState(job, JobState.Running, progress);
        RaiseProgress(job, progress);

        Assert.Equal(0.25, shell.StatusProgress);
        Assert.Equal("Buscando caras · 25 de 100 · quedan 10 min", shell.StatusText);
        Assert.True(shell.HasStatus);
        Assert.Contains(nameof(ShellViewModel.StatusProgress), notified);
        Assert.Contains(nameof(ShellViewModel.StatusText), notified);
        Assert.Contains(nameof(ShellViewModel.HasStatus), notified);

        services.CloseCollection();
    }

    [Fact]
    public async Task JobProgress_AfterReplacingTheJob_DoesNotTouchTheStatus()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        // ExifTool falso: el estado no debe depender de que el equipo tenga ExifTool (tarea 149).
        AppServices services = MetadataTestSupport.Create(tmp, new FakeMetadataExifTool());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);

        await using var engine = new EngineClient(new EngineOptions("fake-engine", string.Empty));
        var oldJob = new AnalysisJob(services.Session!, engine);
        services.CurrentJob = oldJob;
        var newJob = new AnalysisJob(services.Session!, engine);
        services.CurrentJob = newJob;

        var progress = new AnalysisProgress(100, 25, 0, 0, 0, TimeSpan.FromSeconds(5),
            TimeSpan.FromMinutes(10), null);
        SetJobState(oldJob, JobState.Running, progress);
        RaiseProgress(oldJob, progress);

        Assert.Null(shell.StatusProgress);
        Assert.Null(shell.StatusText);

        services.CloseCollection();
    }

    [Fact]
    public async Task ForeignLockWithRecentHeartbeat_OpensReadOnly()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using (CollectionSession.Open(tmp.Root))
        {
            // Primera apertura: crea `argos.db` para que luego se pueda abrir en solo lectura.
        }

        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var shell = new ShellViewModel(services);

        await services.OpenCollectionAsync(tmp.Root);

        Assert.True(shell.IsReadOnly);
        Assert.False(string.IsNullOrWhiteSpace(shell.ReadOnlyReason));

        services.CloseCollection();
    }

    /// <summary>
    /// Deja el trabajo con el estado y la instantánea indicados sin ejecutarlo: el progreso real
    /// solo se puede simular desde fuera de la clase y aquí se prueba cómo lo consume la barra.
    /// </summary>
    private static void SetJobState(AnalysisJob job, JobState state, AnalysisProgress progress)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(AnalysisJob).GetField("_progress", flags)!.SetValue(job, progress);
        typeof(AnalysisJob).GetField("_state", flags)!.SetValue(job, state);
    }

    private static void RaiseProgress(AnalysisJob job, AnalysisProgress progress)
    {
        var handler = (EventHandler<AnalysisProgress>?)typeof(AnalysisJob)
            .GetField("ProgressChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(job);
        handler?.Invoke(job, progress);
    }
}
