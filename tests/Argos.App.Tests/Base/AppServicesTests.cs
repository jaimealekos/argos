using System.Threading;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.App.Tests.Shell;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class AppServicesTests
{
    [Fact]
    public void OpenCollection_ContinuesOnCapturedSynchronizationContext()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        int dispatcherThread = 0;
        int settingsThread = 0;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcherThread = Environment.CurrentManagedThreadId;
                services.SettingsChanged += (_, _) => settingsThread = Environment.CurrentManagedThreadId;

                var frame = new DispatcherFrame();
                _ = dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await services.OpenCollectionAsync(tmp.Root);
                    }
                    finally
                    {
                        services.CloseCollection();
                        frame.Continue = false;
                    }
                });
                Dispatcher.PushFrame(frame);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, TimeSpan.FromSeconds(30));

        Assert.Null(failure);
        // Sin ConfigureAwait(false), el resto de OpenCollectionAsync vuelve al hilo de interfaz.
        Assert.Equal(dispatcherThread, settingsThread);
    }

    [Fact]
    public void UpdateSettings_FromBackgroundThread_NotifiesOnDispatcher()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());

        int dispatcherThread = 0;
        int eventThread = 0;
        Exception? failure = null;

        StaPump.Run(dispatcher =>
        {
            try
            {
                dispatcherThread = Environment.CurrentManagedThreadId;
                services.Dispatcher = dispatcher;
                services.SettingsChanged += (_, _) => eventThread = Environment.CurrentManagedThreadId;

                var worker = new Thread(() => services.UpdateSettings(s => s with { ThumbnailSize = 250 }));
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();

                bool notified = StaPump.PumpUntil(dispatcher,
                    () => eventThread != 0 && !worker.IsAlive,
                    TimeSpan.FromSeconds(5));
                Assert.True(notified, "UpdateSettings no notificó en el despachador");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        }, TimeSpan.FromSeconds(20));

        Assert.Null(failure);
        Assert.Equal(dispatcherThread, eventThread);
        Assert.Equal(250d, services.Settings.ThumbnailSize);
    }

    [Fact]
    public async Task OnScanProgress_WithRetiredSource_DoesNotReactivateStatus()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        // ExifTool falso: el estado no debe depender de que el equipo tenga ExifTool (tarea 149).
        AppServices services = MetadataTestSupport.Create(tmp, new FakeMetadataExifTool());
        var shell = new ShellViewModel(services);
        await services.OpenCollectionAsync(tmp.Root);
        Assert.Null(services.CurrentScan);

        // Progreso rezagado de un escaneo cuya fuente ya se retiró: debe ignorarse.
        using var retired = new CancellationTokenSource();
        services.OnScanProgress(retired, new ScanProgress(10, 5, "A"));

        Assert.Null(services.CurrentScan);
        Assert.Null(shell.StatusText);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task CloseCollectionAsync_DetachesSessionAtOnceAndCompletes()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);

        Task closing = services.CloseCollectionAsync();

        // La sesión desaparece antes de que acabe la liberación en segundo plano.
        Assert.Null(services.Session);
        await closing;
        Assert.False(services.IsClosing);

        // Se puede reabrir la misma colección: las bases quedaron libres.
        await services.OpenCollectionAsync(tmp.Root);
        Assert.NotNull(services.Session);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task CloseCollection_WithPendingThumbnails_ClosesCleanly()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 8; i++)
            tmp.WriteJpeg($"A/{i}.jpg", 800, 600);

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);

        foreach (long photoId in services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id))
            services.Thumbs.Request(photoId, _ => { });

        // Cerrar con miniaturas en vuelo no debe dejar la sesión ni el escaneo a medias.
        services.CloseCollection();

        Assert.Null(services.Session);
        Assert.Null(services.CurrentScan);
    }
}
