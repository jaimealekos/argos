using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Argos.App.Settings;
using Argos.App.Tests.Base;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.Tests.Settings;

/// <summary>Tarea 167: despachador y suscripción del ViewModel de la sección.</summary>
public class WhisperModelViewModelThreadingTests
{
    [Fact]
    public void StatusChanged_FromAnotherThread_ArrivesOnTheInjectedDispatcher()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        using var store = CreateStore(tmp, handler);
        Task? download = null;
        Exception? failure = null;
        int dispatcherThread = 0;
        bool backgroundSeen = false;
        int? storeThread = null;
        int? viewModelThread = null;

        try
        {
            StaPump.Run(dispatcher =>
            {
                try
                {
                    dispatcherThread = Environment.CurrentManagedThreadId;
                    using var viewModel = new WhisperModelViewModel(store, dispatcher);
                    store.StatusChanged += (_, _) =>
                    {
                        int thread = Environment.CurrentManagedThreadId;
                        if (thread != dispatcherThread)
                        {
                            storeThread = thread;
                            backgroundSeen = true;
                        }
                    };
                    viewModel.PropertyChanged += (_, e) =>
                    {
                        if (backgroundSeen && e.PropertyName == nameof(WhisperModelViewModel.StatusText))
                            viewModelThread = Environment.CurrentManagedThreadId;
                    };

                    download = store.DownloadAsync();
                    bool arrived = StaPump.PumpUntil(dispatcher,
                        () => viewModelThread is not null,
                        TimeSpan.FromSeconds(10));
                    Assert.True(arrived, "El aviso del almacén no llegó al despachador.");
                    Assert.Equal(dispatcherThread, viewModelThread);
                    Assert.NotEqual(dispatcherThread, storeThread);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    store.Cancel();
                }
            }, TimeSpan.FromSeconds(20));
        }
        finally
        {
            download?.Wait(TimeSpan.FromSeconds(10));
        }

        Assert.Null(failure);
    }

    [Fact]
    public async Task Dispose_UnsubscribesFromTheStore()
    {
        using var tmp = new TempCollection();
        var handler = new WhisperFakeHandler { ChunkDelay = TimeSpan.FromMilliseconds(20) };
        using var store = CreateStore(tmp, handler);
        var viewModel = new WhisperModelViewModel(store);
        int changes = 0;
        viewModel.PropertyChanged += (_, _) => Interlocked.Increment(ref changes);

        Task download = store.DownloadAsync();
        await WhisperTestSupport.WaitUntilAsync(() => Volatile.Read(ref changes) > 0,
            TimeSpan.FromSeconds(10));
        viewModel.Dispose();
        await Task.Delay(100);
        int afterDispose = Volatile.Read(ref changes);

        store.Cancel();
        await download.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);

        Assert.Equal(afterDispose, Volatile.Read(ref changes));
    }

    private static WhisperModelStore CreateStore(TempCollection tmp, WhisperFakeHandler handler)
    {
        var settings = WhisperTestSupport.Settings(tmp);
        return new WhisperModelStore(settings.Load().Transcriber, Path.Combine(tmp.Root, "whisper"),
            tmp.Root, handler);
    }
}
