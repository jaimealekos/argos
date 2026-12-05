using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Audio;
using Argos.Core.Settings;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 167: descarga del modelo de Whisper con un servidor HTTP falso, sin red.</summary>
public class WhisperModelStoreTests
{
    private static readonly byte[] ModelBytes = Encoding.UTF8.GetBytes("modelo whisper de prueba");
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task DownloadsAndVerifiesTheModel()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) => Task.FromResult(Full(ModelBytes)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);
        var states = new ConcurrentQueue<WhisperModelState>();
        store.StatusChanged += (_, status) => states.Enqueue(status.State);

        Assert.Equal(WhisperModelState.NotInstalled, store.Status.State);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Equal(FinalPath(tmp), store.ModelPath);
        Assert.Equal(ModelBytes, await File.ReadAllBytesAsync(store.ModelPath!));
        Assert.Equal(Hash(ModelBytes), await File.ReadAllTextAsync(FinalPath(tmp) + ".sha256"));
        Assert.False(File.Exists(FinalPath(tmp) + ".part"));
        Assert.Contains(WhisperModelState.Downloading, states);
        Assert.Contains(WhisperModelState.Verifying, states);
        Assert.Contains(WhisperModelState.Installed, states);
    }

    [Fact]
    public async Task ResumesThePartFileWithARangeRequest()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(InstallDir(tmp));
        int offset = 10;
        await File.WriteAllBytesAsync(FinalPath(tmp) + ".part", ModelBytes[..offset]);
        var starts = new ConcurrentQueue<int>();
        var handler = new Handler((request, _) =>
        {
            int start = RangeStart(request);
            starts.Enqueue(start);
            return Task.FromResult(Partial(ModelBytes, start));
        });
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(new[] { offset }, starts);
        Assert.Equal(ModelBytes, await File.ReadAllBytesAsync(FinalPath(tmp)));
    }

    [Fact]
    public async Task AServerThatIgnoresTheRangeRestartsFromScratch()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(InstallDir(tmp));
        await File.WriteAllBytesAsync(FinalPath(tmp) + ".part", Enumerable.Repeat((byte)0x7F, 10).ToArray());
        var handler = new Handler((_, _) => Task.FromResult(Full(ModelBytes)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Equal(ModelBytes, await File.ReadAllBytesAsync(FinalPath(tmp)));
    }

    [Fact]
    public async Task AStalledConnectionIsCutAndResumedWithANewRequest()
    {
        using var tmp = new TempDir();
        var calls = 0;
        var handler = new Handler((request, _) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream(ModelBytes[..8])),
                };
                response.Content.Headers.ContentLength = ModelBytes.Length;
                return Task.FromResult(response);
            }

            return Task.FromResult(Partial(ModelBytes, RangeStart(request)));
        });
        TranscriberSettings settings = Settings(ModelBytes, stallWindow: TimeSpan.FromMilliseconds(200),
            stallMin: 1_000_000);
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(2, calls);
        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Equal(ModelBytes, await File.ReadAllBytesAsync(FinalPath(tmp)));
    }

    [Fact]
    public async Task ABadFingerprintFailsAndDeletesThePartFile()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) => Task.FromResult(Full(ModelBytes)));
        TranscriberSettings settings = Settings(ModelBytes, sha: new string('0', 64));
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.Contains("dañada", store.Status.Error);
        Assert.False(File.Exists(FinalPath(tmp)));
        Assert.False(File.Exists(FinalPath(tmp) + ".part"));
    }

    [Fact]
    public async Task CancelLeavesThePartFileToResume()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new StallingStream(ModelBytes[..8])),
            };
            response.Content.Headers.ContentLength = ModelBytes.Length;
            return Task.FromResult(response);
        });
        TranscriberSettings settings = Settings(ModelBytes, stallWindow: TimeSpan.FromSeconds(30));
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler);

        Task download = store.DownloadAsync();
        await WaitUntil(() => store.Status.BytesDone > 0);
        store.Cancel();
        await download.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(PartLength(tmp) > 0);
        Assert.Equal(WhisperModelState.NotInstalled, store.Status.State);
        Assert.Null(store.Status.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckForUpdateComparesTheServerFingerprint(bool different)
    {
        using var tmp = new TempDir();
        string serverHash = different ? new string('a', 64) : Hash(ModelBytes);
        var handler = new Handler((request, _) => Task.FromResult(
            request.Method == HttpMethod.Head ? Head(serverHash, ModelBytes.Length) : Full(ModelBytes)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        bool available = await store.CheckForUpdateAsync();

        Assert.Equal(different, available);
        Assert.Equal(different, store.Status.UpdateAvailable);
        Assert.Null(store.Status.Error);
        Assert.Equal(WhisperModelState.NotInstalled, store.Status.State);
    }

    [Fact]
    public async Task CheckForUpdateWithoutNetworkLeavesTheStateAndReportsTheError()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) => throw new HttpRequestException("sin red"));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        bool available = await store.CheckForUpdateAsync();

        Assert.False(available);
        Assert.Null(store.Status.UpdateAvailable);
        Assert.NotNull(store.Status.Error);
        Assert.Equal(WhisperModelState.NotInstalled, store.Status.State);
    }

    [Fact]
    public async Task CheckForUpdateReadsTheFingerprintFromThe302WithoutFollowingIt()
    {
        using var tmp = new TempDir();
        string serverHash = new string('b', 64);
        var handler = new Handler((request, _) => Task.FromResult(
            request.Method == HttpMethod.Head ? Redirect(serverHash, ModelBytes.Length) : Full(ModelBytes)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        bool available = await store.CheckForUpdateAsync().WaitAsync(DownloadTimeout);

        Assert.True(available);
        Assert.Equal(true, store.Status.UpdateAvailable);
        Assert.Null(store.Status.Error);
    }

    [Fact]
    public async Task CheckForUpdateWithoutFingerprintReportsItInsteadOfClaimingNoUpdate()
    {
        using var tmp = new TempDir();
        var handler = new Handler((request, _) => Task.FromResult(
            request.Method == HttpMethod.Head ? new HttpResponseMessage(HttpStatusCode.OK) : Full(ModelBytes)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        bool available = await store.CheckForUpdateAsync().WaitAsync(DownloadTimeout);

        Assert.False(available);
        Assert.Null(store.Status.UpdateAvailable);
        Assert.Contains("huella", store.Status.Error);
    }

    [Fact]
    public async Task ADripThatDoesNotReachTheMinimumSpeedIsCutAndResumed()
    {
        using var tmp = new TempDir();
        var calls = 0;
        var handler = new Handler((request, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                return Task.FromResult(Slow(ModelBytes, chunk: 1, delayMs: 50));

            return Task.FromResult(Partial(ModelBytes, RangeStart(request)));
        });
        TranscriberSettings settings = Settings(ModelBytes, stallWindow: TimeSpan.FromMilliseconds(200),
            stallMin: 1_000_000);
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.True(calls >= 2);
        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Equal(ModelBytes, await File.ReadAllBytesAsync(FinalPath(tmp)));
    }

    [Fact]
    public async Task MaxAttemptsWithoutProgressFailsWithTheLastError()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new StallingStream([])),
            };
            response.Content.Headers.ContentLength = ModelBytes.Length;
            return Task.FromResult(response);
        });
        TranscriberSettings settings = Settings(ModelBytes, stallWindow: TimeSpan.FromMilliseconds(50),
            maxAttempts: 2);
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.Contains("2 intentos", store.Status.Error);
        Assert.Contains("Último error:", store.Status.Error);
    }

    [Fact]
    public async Task ServerThatNeverAnswersHitsTheHeaderTimeoutAndFails()
    {
        using var tmp = new TempDir();
        var calls = 0;
        var handler = new Handler(async (_, ct) =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("No se llega aquí: la espera solo acaba cancelada.");
        });
        TranscriberSettings settings = Settings(ModelBytes, maxAttempts: 2);
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), handler)
        {
            HeaderTimeout = TimeSpan.FromMilliseconds(100),
        };

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.True(calls >= 2);
    }

    [Fact]
    public async Task NotEnoughFreeSpaceFailsBeforeDownloading()
    {
        using var tmp = new TempDir();
        var calls = 0;
        var handler = new Handler((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(Full(ModelBytes));
        });
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);
        store.FreeSpaceProbe = (_, _) => false;

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.Contains("GB libres", store.Status.Error);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task NotFoundFailsWithTheHttpCode()
    {
        using var tmp = new TempDir();
        var handler = new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Failed, store.Status.State);
        Assert.Contains("404", store.Status.Error);
    }

    [Fact]
    public async Task StatusChangedIsLimitedToAboutFourPerSecondDuringTheDownload()
    {
        using var tmp = new TempDir();
        byte[] content = Enumerable.Range(0, 80).Select(value => (byte)value).ToArray();
        var handler = new Handler((_, _) => Task.FromResult(Slow(content, chunk: 1, delayMs: 15)));
        using var store = new WhisperModelStore(Settings(content), InstallDir(tmp), AppDir(tmp), handler);
        var times = new List<DateTime>();
        store.StatusChanged += (_, status) =>
        {
            if (status.State == WhisperModelState.Downloading)
            {
                lock (times)
                    times.Add(DateTime.UtcNow);
            }
        };

        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        lock (times)
        {
            Assert.True(times.Count > 1);
            foreach (DateTime time in times)
            {
                int inWindow = times.Count(candidate =>
                    candidate >= time && candidate < time + TimeSpan.FromSeconds(1));
                Assert.True(inWindow <= 5, $"{inWindow} eventos en un segundo.");
            }
        }
    }

    [Fact]
    public async Task AnUpdateVerifiesWithTheSizeAndFingerprintAnnouncedByTheServer()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(InstallDir(tmp));
        byte[] nuevo = Encoding.UTF8.GetBytes("modelo whisper nuevo");
        string viejoHash = Hash(ModelBytes);
        await File.WriteAllBytesAsync(FinalPath(tmp), ModelBytes);
        await File.WriteAllTextAsync(FinalPath(tmp) + ".sha256", viejoHash);

        var handler = new Handler((request, _) => Task.FromResult(
            request.Method == HttpMethod.Head ? Head(Hash(nuevo), nuevo.Length) : Full(nuevo)));
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        Assert.True(await store.CheckForUpdateAsync());
        await store.DownloadAsync().WaitAsync(DownloadTimeout);

        Assert.Equal(WhisperModelState.Installed, store.Status.State);
        Assert.Equal(nuevo, await File.ReadAllBytesAsync(FinalPath(tmp)));
        Assert.Equal(Hash(nuevo), await File.ReadAllTextAsync(FinalPath(tmp) + ".sha256"));
    }

    [Fact]
    public async Task ASecondConcurrentDownloadReturnsTheSameTask()
    {
        using var tmp = new TempDir();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return Full(ModelBytes);
        });
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp), handler);

        Task first = store.DownloadAsync();
        Task second = store.DownloadAsync();

        Assert.Same(first, second);
        gate.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void SearchOrderIsExplicitThenInstallThenBesideTheApp()
    {
        using var tmp = new TempDir();
        string explicitPath = Path.Combine(tmp.Root, "explicito.bin");
        File.WriteAllBytes(explicitPath, [1]);
        Directory.CreateDirectory(InstallDir(tmp));
        File.WriteAllBytes(FinalPath(tmp), [2]);
        Directory.CreateDirectory(Path.Combine(AppDir(tmp), "models", "whisper"));
        File.WriteAllBytes(Path.Combine(AppDir(tmp), "models", "whisper", TranscriberSettings.ModelFileName), [3]);
        var settings = Settings(ModelBytes) with { ModelPath = explicitPath };
        using var store = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp), new Handler((_, _) =>
            Task.FromResult(Full(ModelBytes))));

        Assert.Equal(explicitPath, store.ModelPath);
        Assert.Equal(WhisperModelState.Installed, store.Status.State);

        File.Delete(explicitPath);
        using var installFirst = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp),
            new Handler((_, _) => Task.FromResult(Full(ModelBytes))));
        Assert.Equal(FinalPath(tmp), installFirst.ModelPath);

        File.Delete(FinalPath(tmp));
        using var bundled = new WhisperModelStore(settings, InstallDir(tmp), AppDir(tmp),
            new Handler((_, _) => Task.FromResult(Full(ModelBytes))));
        Assert.Equal(Path.Combine(AppDir(tmp), "models", "whisper", TranscriberSettings.ModelFileName),
            bundled.ModelPath);
    }

    [Fact]
    public void InitialStatusReportsThePartFileSize()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(InstallDir(tmp));
        File.WriteAllBytes(FinalPath(tmp) + ".part", new byte[5]);
        using var store = new WhisperModelStore(Settings(ModelBytes), InstallDir(tmp), AppDir(tmp),
            new Handler((_, _) => Task.FromResult(Full(ModelBytes))));

        Assert.Equal(WhisperModelState.NotInstalled, store.Status.State);
        Assert.Equal(5, store.Status.BytesDone);
        Assert.Equal(ModelBytes.Length, store.Status.BytesTotal);
    }

    private static TranscriberSettings Settings(byte[] content,
        string url = "https://models.test/whisper.bin", long? size = null, string? sha = null,
        TimeSpan? stallWindow = null, double stallMin = 0, int maxAttempts = 5) =>
        new()
        {
            ModelUrl = url,
            ModelSize = size ?? content.Length,
            ModelSha256 = sha ?? Hash(content),
            StallWindow = stallWindow ?? TimeSpan.FromSeconds(5),
            StallMinBytesPerSecond = stallMin,
            MaxAttempts = maxAttempts,
        };

    private static string InstallDir(TempDir tmp) => Path.Combine(tmp.Root, "install");

    private static string AppDir(TempDir tmp) => Path.Combine(tmp.Root, "app");

    private static string FinalPath(TempDir tmp) =>
        Path.Combine(InstallDir(tmp), TranscriberSettings.ModelFileName);

    private static long PartLength(TempDir tmp)
    {
        var info = new FileInfo(FinalPath(tmp) + ".part");
        return info.Exists ? info.Length : 0;
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static HttpResponseMessage Full(byte[] content)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        response.Content.Headers.ContentLength = content.Length;
        return response;
    }

    private static HttpResponseMessage Partial(byte[] content, int offset)
    {
        byte[] rest = content[offset..];
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(rest),
        };
        response.Content.Headers.ContentRange =
            new ContentRangeHeaderValue(offset, content.Length - 1, content.Length);
        response.Content.Headers.ContentLength = rest.Length;
        return response;
    }

    private static HttpResponseMessage Head(string hash, long size)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("X-Linked-ETag", "\"" + hash + "\"");
        response.Headers.TryAddWithoutValidation("X-Linked-Size", size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private static HttpResponseMessage Redirect(string hash, long size)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri("https://cdn.test/whisper.bin");
        response.Headers.TryAddWithoutValidation("X-Linked-ETag", "\"" + hash + "\"");
        response.Headers.TryAddWithoutValidation("X-Linked-Size",
            size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private static HttpResponseMessage Slow(byte[] content, int chunk, int delayMs)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new SlowStream(content, chunk, delayMs)),
        };
        response.Content.Headers.ContentLength = content.Length;
        return response;
    }

    private static int RangeStart(HttpRequestMessage request) =>
        request.Headers.Range?.Ranges.FirstOrDefault()?.From is { } from ? (int)from : 0;

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
                return;
            await Task.Delay(25);
        }

        Assert.True(condition(), "La condición no se cumplió a tiempo.");
    }

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        public Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) =>
            _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            _respond(request, ct);
    }

    /// <summary>Entrega unos bytes y después deja de responder, como una conexión atascada.</summary>
    private sealed class StallingStream(byte[] prefix) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_offset < prefix.Length)
            {
                int count = Math.Min(buffer.Length, prefix.Length - _offset);
                prefix.AsMemory(_offset, count).CopyTo(buffer);
                _offset += count;
                return count;
            }

            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Entrega el contenido por goteo, con una pausa entre trozos.</summary>
    private sealed class SlowStream(byte[] content, int chunk, int delayMs) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => content.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_offset >= content.Length)
                return 0;

            await Task.Delay(delayMs, ct);
            int count = Math.Min(Math.Min(buffer.Length, chunk), content.Length - _offset);
            content.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
