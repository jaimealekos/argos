using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Settings;
using NAudio.Lame;
using NAudio.Wave;
using Xunit;

namespace Argos.App.Tests.Memory;

/// <summary>Tarea 120: grabación de entrevista sin ventana.</summary>
public class InterviewControllerTests
{
    [Fact]
    public async Task ToggleTwice_SplitsAndSavesRecordingForCurrentPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        var controller = new InterviewController(services)
        {
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 2),
        };
        await controller.ToggleAsync();
        Assert.True(controller.IsRecording);
        Assert.False(string.IsNullOrEmpty(controller.CurrentPhotoRelPath));

        await controller.ToggleAsync();

        Assert.False(controller.IsRecording);
        string audioDir = services.Session.AudioDir;
        string mp3 = Assert.Single(Directory.GetFiles(audioDir, "*.mp3"));
        Assert.StartsWith("1_", Path.GetFileName(mp3));
        Recording recording = Assert.Single(services.Session.Db.Catalog.GetRecordings(photoId));
        Assert.Equal(Path.GetFileName(mp3), recording.FileName);
        Assert.InRange(recording.DurationMs, 1900, 2100);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task RecordingInReadOnlyCollection_SavesThroughTemporaryWritableSession()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        long photoId;
        var first = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await first.OpenCollectionAsync(tmp.Root);
        photoId = first.Session!.Db.Catalog.GetPhotos().Single().Id;
        await first.CloseCollectionAsync();

        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService())
        {
            OpenSession = path => CollectionSession.Open(path,
                new CollectionOpenOptions(ForceReadOnly: true)),
        };
        await services.OpenCollectionAsync(tmp.Root);
        Assert.True(services.Session!.ReadOnly);
        services.CurrentPhotoProvider = () => photoId;

        var controller = new InterviewController(services)
        {
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 2),
        };
        await controller.ToggleAsync();
        await controller.ToggleAsync();

        await services.CloseCollectionAsync();
        using var check = CollectionSession.Open(tmp.Root);
        Assert.Single(check.Db.Catalog.GetRecordings(photoId));
        Assert.Single(Directory.GetFiles(check.AudioDir, "*.mp3"));
    }

    [Fact]
    public async Task ClosingCollectionWhileRecording_ClosesWavAndWritesStop()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        services.Interview.EncoderOverride = new FailingEncoder();
        services.Interview.SourceFactoryOverride = () => new FakeAudioSource(seconds: 2);
        await services.Interview.ToggleAsync();
        await services.CloseCollectionAsync();

        string grabbing = Path.Combine(tmp.ArgosDir, "audio", "grabando");
        string wav = Assert.Single(Directory.GetFiles(grabbing, "*.wav"));
        string journal = Path.ChangeExtension(wav, ".jsonl");
        Assert.True(File.Exists(journal));
        Assert.NotNull(InterviewJournal.Read(journal).StopMs);
        Assert.Single(dialogs.Errors);

        using var reader = new WaveFileReader(wav);
        Assert.InRange(reader.TotalTime.TotalSeconds, 1.9, 2.1);
    }

    [Fact]
    public async Task OpeningCollection_RecoversInterruptedRecordingAndToasts()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        await services.CloseCollectionAsync();

        string grabbing = Path.Combine(tmp.ArgosDir, "audio", "grabando");
        Directory.CreateDirectory(grabbing);
        string wav = Path.Combine(grabbing, "20261119214000.wav");
        WriteWav(wav, seconds: 2);
        string journal = Path.ChangeExtension(wav, ".jsonl");
        InterviewJournal.WriteStart(journal, new WaveFormatInfo(44100, 1, 16),
            new DateTimeOffset(2026, 11, 19, 20, 40, 0, TimeSpan.Zero));
        InterviewJournal.WritePhoto(journal, 0, photoId, "A/1.jpg");

        await services.OpenCollectionAsync(tmp.Root);
        await MemoryTestSupport.WaitUntil(() => !File.Exists(wav) && !File.Exists(journal), timeoutMs: 10000);

        Assert.Contains(dialogs.Toasts,
            toast => toast.StartsWith("Recuperada una grabación interrumpida", StringComparison.Ordinal));
        await services.CloseCollectionAsync();
        using var check = CollectionSession.Open(tmp.Root);
        Assert.Single(check.Db.Catalog.GetRecordings(photoId));
    }

    [Fact]
    public async Task ToggleWithoutSession_ShowsToastInsteadOfDoingNothing()
    {
        using var tmp = new TempCollection();
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);

        await services.Interview.ToggleAsync();

        Assert.False(services.Interview.IsRecording);
        Assert.Contains(dialogs.Toasts,
            toast => toast.Contains("colección", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FailedStart_DeletesOrphanWavAndJournal()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        services.Interview.SourceFactoryOverride = () => new ThrowingStartAudioSource();

        await services.Interview.ToggleAsync();

        Assert.False(services.Interview.IsRecording);
        Assert.Single(dialogs.Errors);
        string grabbing = Path.Combine(tmp.ArgosDir, "audio", "grabando");
        Assert.True(!Directory.Exists(grabbing) || Directory.GetFiles(grabbing).Length == 0);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task CaptureFailureMidRecording_StopsAndKeepsWavWithStop()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        var source = new FailableAudioSource(seconds: 1);
        services.Interview.EncoderOverride = new FailingEncoder();
        services.Interview.SourceFactoryOverride = () => source;
        await services.Interview.ToggleAsync();
        Assert.True(services.Interview.IsRecording);

        source.Fail(new IOException("Micrófono desconectado."));

        await MemoryTestSupport.WaitUntil(() => !services.Interview.IsRecording);
        string grabbing = Path.Combine(tmp.ArgosDir, "audio", "grabando");
        await MemoryTestSupport.WaitUntil(() =>
            Directory.GetFiles(grabbing, "*.wav").Length == 1 && dialogs.Errors.Count > 0);

        string wav = Assert.Single(Directory.GetFiles(grabbing, "*.wav"));
        string journal = Path.ChangeExtension(wav, ".jsonl");
        Assert.True(File.Exists(journal));
        Assert.NotNull(InterviewJournal.Read(journal).StopMs);
        Assert.Contains(dialogs.Errors,
            error => error.Message.Contains("Micrófono desconectado", StringComparison.Ordinal));
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task ThrowingClose_StillStopsWritesStopAndKeepsWav()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        services.Interview.EncoderOverride = new FailingEncoder();
        services.Interview.SourceFactoryOverride = () => new ThrowingCloseAudioSource(seconds: 1);
        await services.Interview.ToggleAsync();

        await services.Interview.StopAsync();

        Assert.False(services.Interview.IsRecording);
        string grabbing = Path.Combine(tmp.ArgosDir, "audio", "grabando");
        string wav = Assert.Single(Directory.GetFiles(grabbing, "*.wav"));
        Assert.NotNull(InterviewJournal.Read(Path.ChangeExtension(wav, ".jsonl")).StopMs);
        Assert.Contains(dialogs.Errors,
            error => error.Message.Contains("disco", StringComparison.Ordinal));
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task Recovery_SkipsWavThatIsAlreadyBeingProcessed()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        var encoder = new BlockingEncoder();
        services.Interview.EncoderOverride = encoder;
        services.Interview.SourceFactoryOverride = () => new FakeAudioSource(seconds: 2);
        await services.Interview.ToggleAsync();

        Task stopping = services.Interview.StopAsync();
        encoder.WaitUntilStarted();
        await services.Interview.RecoverPendingAsync(services.Session, CancellationToken.None);

        Assert.Equal(1, encoder.Calls);
        Assert.False(stopping.IsCompleted);

        encoder.Release();
        await stopping;
        await MemoryTestSupport.WaitUntil(() => !services.Interview.IsProcessing);
        Assert.Single(Directory.GetFiles(services.Session.AudioDir, "*.mp3"));
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task Start_ExposesLiveWaveformAndInitialSessionPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        var controller = new InterviewController(services)
        {
            EncoderOverride = new FailingEncoder(),
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 0.2),
        };
        bool liveWaveformChanged = false;
        controller.PropertyChanged += (_, args) =>
            liveWaveformChanged |= args.PropertyName == nameof(InterviewController.LiveWaveform);

        await controller.ToggleAsync();

        Assert.NotNull(controller.LiveWaveform);
        Assert.True(liveWaveformChanged);
        InterviewPhotoEvent first = Assert.Single(controller.SessionPhotos);
        Assert.Equal(0, first.Ms);
        Assert.Equal(photoId, first.PhotoId);

        await controller.StopAsync();
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task SamplePhoto_NewPhoto_AddsSessionEventAndRaisesChanged()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        var photos = services.Session!.Db.Catalog.GetPhotos().OrderBy(photo => photo.RelPath).ToList();
        long firstPhotoId = photos[0].Id;
        long secondPhotoId = photos[1].Id;
        services.CurrentPhotoProvider = () => firstPhotoId;

        var controller = new InterviewController(services)
        {
            EncoderOverride = new FailingEncoder(),
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 1),
        };
        int changes = 0;
        controller.SessionPhotosChanged += (_, _) => changes++;
        await controller.ToggleAsync();
        Assert.Single(controller.SessionPhotos);

        services.CurrentPhotoProvider = () => secondPhotoId;
        controller.SamplePhoto();

        Assert.Equal(2, controller.SessionPhotos.Count);
        InterviewPhotoEvent last = controller.SessionPhotos[^1];
        Assert.Equal(secondPhotoId, last.PhotoId);
        Assert.Equal("B/2.jpg", last.RelPath);
        Assert.True(changes > 0);

        await controller.StopAsync();
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task Stop_ClearsLiveWaveformAndKeepsSessionPhotos()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        long photoId = services.Session!.Db.Catalog.GetPhotos().Single().Id;
        services.CurrentPhotoProvider = () => photoId;

        var controller = new InterviewController(services)
        {
            EncoderOverride = new FailingEncoder(),
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 0.2),
        };
        int liveWaveformChanges = 0;
        controller.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(InterviewController.LiveWaveform))
                liveWaveformChanges++;
        };
        await controller.ToggleAsync();
        Assert.NotEmpty(controller.SessionPhotos);
        Assert.True(liveWaveformChanges > 0);

        liveWaveformChanges = 0;
        await controller.StopAsync();

        Assert.Null(controller.LiveWaveform);
        Assert.True(liveWaveformChanges > 0);
        Assert.NotEmpty(controller.SessionPhotos);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task SecondStart_StartsWithOnlyTheInitialSessionPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("B/2.jpg");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        await services.OpenCollectionAsync(tmp.Root);
        var photos = services.Session!.Db.Catalog.GetPhotos().OrderBy(photo => photo.RelPath).ToList();
        long firstPhotoId = photos[0].Id;
        long secondPhotoId = photos[1].Id;
        services.CurrentPhotoProvider = () => firstPhotoId;

        var controller = new InterviewController(services)
        {
            EncoderOverride = new FailingEncoder(),
            SourceFactoryOverride = () => new FakeAudioSource(seconds: 0.2),
        };
        await controller.ToggleAsync();
        services.CurrentPhotoProvider = () => secondPhotoId;
        controller.SamplePhoto();
        Assert.Equal(2, controller.SessionPhotos.Count);
        await controller.StopAsync();

        services.CurrentPhotoProvider = () => firstPhotoId;
        await controller.ToggleAsync();

        InterviewPhotoEvent initial = Assert.Single(controller.SessionPhotos);
        Assert.Equal(0, initial.Ms);
        Assert.Equal(firstPhotoId, initial.PhotoId);

        await controller.StopAsync();
        await services.CloseCollectionAsync();
    }

    private static void WriteWav(string path, double seconds)
    {
        var format = new WaveFormat(44100, 16, 1);
        using var writer = new WaveFileWriter(path, format);
        int samples = (int)(44100 * seconds);
        byte[] buffer = new byte[samples * 2];
        for (int index = 0; index < samples; index++)
        {
            short sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * index / 44100));
            buffer[index * 2] = (byte)(sample & 0xFF);
            buffer[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        writer.Write(buffer, 0, buffer.Length);
    }

    private sealed class FailingEncoder : IInterviewMp3Encoder
    {
        public void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format,
            string outputPath) => throw new InvalidOperationException("No se pudo cargar el codificador.");
    }

    private sealed class BlockingEncoder : IInterviewMp3Encoder
    {
        private readonly ManualResetEventSlim _started = new(false);
        private readonly ManualResetEventSlim _release = new(false);

        public int Calls { get; private set; }

        public void WaitUntilStarted() => Assert.True(_started.Wait(TimeSpan.FromSeconds(10)));

        public void Release() => _release.Set();

        public void Encode(string wavPath, long dataOffset, long byteLength, WaveFormatInfo format,
            string outputPath)
        {
            Calls++;
            _started.Set();
            Assert.True(_release.Wait(TimeSpan.FromSeconds(10)));

            var waveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
            using var input = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            input.Position = dataOffset;
            using var output = new LameMP3FileWriter(outputPath, waveFormat, 320);
            byte[] buffer = new byte[64 * 1024];
            long remaining = byteLength;
            while (remaining > 0)
            {
                int read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read <= 0)
                    break;
                output.Write(buffer, 0, read);
                remaining -= read;
            }
        }
    }

    private class TestAudioSource
    {
        protected const int SampleRate = 44100;

        protected TestAudioSource(double seconds)
        {
            Format = new WaveFormatInfo(SampleRate, 1, 16);
            Samples = (int)(SampleRate * seconds);
        }

        public WaveFormatInfo Format { get; }

        public int Samples { get; }

        public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

        public event EventHandler<Exception>? RecordingStopped;

        protected void EmitPcm()
        {
            var bytes = new byte[Samples * 2];
            const double amplitude = 0.5 * short.MaxValue;
            for (int index = 0; index < Samples; index++)
            {
                short sample = (short)(amplitude * Math.Sin(2 * Math.PI * 440 * index / SampleRate));
                bytes[index * 2] = (byte)(sample & 0xFF);
                bytes[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }
            DataAvailable?.Invoke(this, bytes);
        }

        protected void RaiseFailure(Exception exception) => RecordingStopped?.Invoke(this, exception);
    }

    private sealed class FailableAudioSource : TestAudioSource, IAudioSource, IAudioSourceFailure
    {
        public FailableAudioSource(double seconds)
            : base(seconds)
        {
        }

        public void Start() => EmitPcm();

        public void Stop()
        {
        }

        public void Dispose()
        {
        }

        public void Fail(Exception exception) => RaiseFailure(exception);
    }

    private sealed class ThrowingStartAudioSource : IAudioSource
    {
        public WaveFormatInfo Format { get; } = new(44100, 1, 16);

        public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable
        {
            add { }
            remove { }
        }

        public void Start() => throw new IOException("No hay micrófono disponible.");

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class ThrowingCloseAudioSource : TestAudioSource, IAudioSource
    {
        public ThrowingCloseAudioSource(double seconds)
            : base(seconds)
        {
        }

        public void Start() => EmitPcm();

        public void Stop() => throw new IOException("El disco está lleno.");

        public void Dispose() => throw new IOException("El micrófono se ha desconectado.");
    }

    private sealed class FakeAudioSource : IAudioSource
    {
        private const int SampleRate = 44100;

        private readonly int _sampleCount;

        public FakeAudioSource(double seconds)
        {
            Format = new WaveFormatInfo(SampleRate, 1, 16);
            _sampleCount = (int)(SampleRate * seconds);
        }

        public WaveFormatInfo Format { get; }

        public event EventHandler<ReadOnlyMemory<byte>>? DataAvailable;

        public void Start() => DataAvailable?.Invoke(this, SyntheticPcm());

        public void Stop()
        {
        }

        public void Dispose()
        {
        }

        private byte[] SyntheticPcm()
        {
            var bytes = new byte[_sampleCount * 2];
            const double amplitude = 0.5 * short.MaxValue;
            for (int index = 0; index < _sampleCount; index++)
            {
                short sample = (short)(amplitude * Math.Sin(2 * Math.PI * 440 * index / SampleRate));
                bytes[index * 2] = (byte)(sample & 0xFF);
                bytes[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }
            return bytes;
        }
    }
}
