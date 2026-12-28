using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Engine;
using Argos.Core.Settings;
using Argos.Core.Tests.Storage;
using Argos.Engine.Protocol;
using Xunit;

namespace Argos.Core.Tests.Engine;

public class EngineClientTests
{
    private const string EngineRelativePath = "src/Argos.Engine/bin/Release/net10.0-windows/win-x64/argos-engine.exe";
    private const int VectorDimension = 512;
    private const int ConcurrentImageCount = 50;
    private const int ImageSide = 16;
    private const int SignatureLength = 8;
    private const int InFlightLimit = 2;
    private const int InFlightRequests = 5;
    private const int RequestTimeoutMs = 300;
    private const int HangRetryTimeoutMs = 3000;
    private const int WaitTimeoutMs = 5000;
    private const int KillWaitMs = 5000;
    private const int FakeProcessIdBase = 100000;

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    // --- Pruebas de integración con el ejecutable real en modo --fake ---

    [Fact]
    public async Task GetInfoReportsFakeModels()
    {
        var exe = RequireEngine();
        await using var client = new EngineClient(FakeOptions(exe));

        var info = await client.GetInfoAsync(TestToken);

        Assert.Equal("fake-faces", info.FaceModelId);
        Assert.Equal("fake-clip", info.ImageTextModelId);
        Assert.Equal("CPU", info.Device);
        Assert.True(client.IsRunning);
    }

    [Fact]
    public async Task FiftyConcurrentImageVectorsKeepTheirCorrelation()
    {
        var exe = RequireEngine();
        using var tmp = new TempDir();
        var paths = new string[ConcurrentImageCount];
        for (var i = 0; i < paths.Length; i++)
        {
            paths[i] = Path.Combine(tmp.Root, $"foto{i}.png");
            WritePng(paths[i], ImageSide, ImageSide, i);
        }

        await using var client = new EngineClient(FakeOptions(exe));

        var vectors = await Task.WhenAll(paths.Select(p => client.ImageVectorAsync(p, 1, TestToken)));

        Assert.All(vectors, v => Assert.Equal(VectorDimension, v.Length));
        Assert.Equal(ConcurrentImageCount, vectors.Select(Signature).Distinct().Count());
    }

    [Fact]
    public async Task MissingImagePathFailsThatRequestOnly()
    {
        var exe = RequireEngine();
        using var tmp = new TempDir();
        await using var client = new EngineClient(FakeOptions(exe));

        await Assert.ThrowsAsync<EngineRequestException>(
            () => client.ImageVectorAsync(Path.Combine(tmp.Root, "no-existe.png"), 1, TestToken));

        var vector = await client.TextVectorAsync("hola", TestToken);
        Assert.Equal(VectorDimension, vector.Length);
    }

    [Fact]
    public async Task KillingEngineProcessBetweenCallsRelaunchesIt()
    {
        var exe = RequireEngine();
        await using var client = new EngineClient(FakeOptions(exe));

        var first = await client.TextVectorAsync("uno", TestToken);
        Assert.Equal(VectorDimension, first.Length);
        Assert.True(client.IsRunning);

        var pid = client.ProcessId;
        Assert.NotNull(pid);
        KillProcess(pid!.Value);

        var second = await client.TextVectorAsync("dos", TestToken);
        Assert.Equal(VectorDimension, second.Length);
        Assert.True(client.IsRunning);
    }

    [Fact]
    public async Task DisposeAsyncTerminatesEngineProcess()
    {
        var exe = RequireEngine();
        var client = new EngineClient(FakeOptions(exe));
        try
        {
            await client.TextVectorAsync("hola", TestToken);
            Assert.True(client.IsRunning);

            var pid = client.ProcessId;
            Assert.NotNull(pid);

            await client.DisposeAsync();

            Assert.False(client.IsRunning);
            Assert.Throws<ArgumentException>(() => Process.GetProcessById(pid!.Value));
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    // --- Pruebas con un proceso simulado: cuelgue, muerte, cancelación y orden inverso ---

    [Fact]
    public async Task HungEngineTimesOutAndSingleRetrySucceeds()
    {
        var factory = new FakeEngineFactory(index => index == 0 ? FakeBehavior.Hang : FakeBehavior.Respond);
        // Margen amplio: en la suite completa, con carga, 300 ms no bastaban para la respuesta del reintento.
        var options = new EngineOptions("fake-engine", string.Empty, RequestTimeout: TimeSpan.FromMilliseconds(HangRetryTimeoutMs));
        await using var client = new EngineClient(options, factory.Create);

        var vector = await client.TextVectorAsync("hola", TestToken);

        Assert.Equal(VectorDimension, vector.Length);
        Assert.Equal(2, factory.LaunchCount);
    }

    [Fact]
    public async Task DeadEngineIsRelaunchedAndRetriedOnce()
    {
        var factory = new FakeEngineFactory(index => index == 0 ? FakeBehavior.Die : FakeBehavior.Respond);
        var options = new EngineOptions("fake-engine", string.Empty);
        await using var client = new EngineClient(options, factory.Create);

        var vector = await client.TextVectorAsync("hola", TestToken);

        Assert.Equal(VectorDimension, vector.Length);
        Assert.Equal(2, factory.LaunchCount);
    }

    [Fact]
    public async Task EngineThatAlwaysDiesFailsAfterOneRetry()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Die);
        var options = new EngineOptions("fake-engine", string.Empty);
        await using var client = new EngineClient(options, factory.Create);

        await Assert.ThrowsAsync<EngineUnavailableException>(
            () => client.TextVectorAsync("hola", TestToken));

        Assert.Equal(2, factory.LaunchCount);
    }

    [Fact]
    public async Task ThreeCrashesInWindowMakeClientPermanentlyUnavailable()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Die);
        var options = new EngineOptions("fake-engine", string.Empty);
        await using var client = new EngineClient(options, factory.Create);

        await Assert.ThrowsAsync<EngineUnavailableException>(() => client.TextVectorAsync("uno", TestToken));
        await Assert.ThrowsAsync<EngineUnavailableException>(() => client.TextVectorAsync("dos", TestToken));
        await Assert.ThrowsAsync<EngineUnavailableException>(() => client.TextVectorAsync("tres", TestToken));

        Assert.Equal(3, factory.LaunchCount);
    }

    [Fact]
    public async Task InFlightCancellationStopsWaitingAndClientKeepsWorking()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Hold);
        var options = new EngineOptions("fake-engine", string.Empty, RequestTimeout: TimeSpan.FromSeconds(30));
        await using var client = new EngineClient(options, factory.Create);

        using var cts = new CancellationTokenSource();
        var pending = client.TextVectorAsync("hola", cts.Token);
        await WaitUntilAsync(() => factory.Received >= 1, TimeSpan.FromMilliseconds(WaitTimeoutMs));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        factory.Release.Set();
        var next = await client.TextVectorAsync("adios", TestToken);
        Assert.Equal(VectorDimension, next.Length);
    }

    [Fact]
    public async Task RequestsBeyondMaxInFlightWaitTheirTurn()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Hold);
        var options = new EngineOptions("fake-engine", string.Empty, MaxInFlight: InFlightLimit);
        await using var client = new EngineClient(options, factory.Create);

        var tasks = Enumerable.Range(0, InFlightRequests)
            .Select(i => client.TextVectorAsync($"texto{i}", TestToken))
            .ToArray();

        await WaitUntilAsync(() => factory.Received >= InFlightLimit, TimeSpan.FromMilliseconds(WaitTimeoutMs));
        Assert.Equal(InFlightLimit, factory.PeakInFlight);
        Assert.Equal(InFlightLimit, factory.Received);

        factory.Release.Set();

        var vectors = await Task.WhenAll(tasks);
        Assert.All(vectors, v => Assert.Equal(VectorDimension, v.Length));
        Assert.True(factory.PeakInFlight <= InFlightLimit);
    }

    [Fact]
    public async Task ResponsesArrivingOutOfOrderAreCorrelatedById()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Reverse);
        var options = new EngineOptions("fake-engine", string.Empty, MaxInFlight: InFlightLimit);
        await using var client = new EngineClient(options, factory.Create);

        var first = client.TextVectorAsync("AAAA", TestToken);
        var second = client.TextVectorAsync("BBBBBB", TestToken);
        var results = await Task.WhenAll(first, second);

        Assert.Equal("AAAA".Length, results[0][0]);
        Assert.Equal("BBBBBB".Length, results[1][0]);
    }

    [Fact]
    public async Task MissingExecutableReportsItsPath()
    {
        using var tmp = new TempDir();
        var missing = Path.Combine(tmp.Root, "argos-engine-inexistente.exe");
        await using var client = new EngineClient(new EngineOptions(missing, tmp.Root, Fake: true));

        var ex = await Assert.ThrowsAsync<EngineUnavailableException>(
            () => client.TextVectorAsync("hola", TestToken));

        Assert.Contains(missing, ex.Message);
    }

    [Fact]
    public async Task DisposeAsyncStopsSimulatedProcess()
    {
        var factory = new FakeEngineFactory(_ => FakeBehavior.Respond);
        var options = new EngineOptions("fake-engine", string.Empty);
        var client = new EngineClient(options, factory.Create);
        try
        {
            await client.TextVectorAsync("hola", TestToken);
            Assert.True(client.IsRunning);

            await client.DisposeAsync();

            Assert.False(client.IsRunning);
            Assert.NotNull(factory.Last);
            Assert.True(factory.Last!.HasExited);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    // --- DefaultOptions ---

    [Fact]
    public void DefaultOptionsUsesPathsBesideArgosExe()
    {
        var options = EngineClient.DefaultOptions(new AppSettings());

        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "argos-engine.exe"), options.ExecutablePath);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "models"), options.ModelsPath);
    }

    [Fact]
    public void DefaultOptionsHonoursSettingsOverrides()
    {
        var options = EngineClient.DefaultOptions(new AppSettings
        {
            EnginePath = @"D:\apps\argos-engine.exe",
            ModelsPath = @"D:\apps\models",
        });

        Assert.Equal(@"D:\apps\argos-engine.exe", options.ExecutablePath);
        Assert.Equal(@"D:\apps\models", options.ModelsPath);
    }

    // --- Ayudas ---

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("La condición no se cumplió a tiempo.");
            }

            await Task.Delay(10, TestToken);
        }
    }

    private static string RequireEngine()
    {
        var exe = FindEngineExecutable();
        if (exe is null)
        {
            Assert.Skip("No hay argos-engine.exe compilado; se salta la prueba de integración.");
        }

        return exe!;
    }

    private static string? FindEngineExecutable()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Argos.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            return null;
        }

        var path = Path.Combine(dir.FullName, EngineRelativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? path : null;
    }

    private static EngineOptions FakeOptions(string executable)
        => new(executable, Path.GetTempPath(), ForceCpu: false, Fake: true);

    private static string Signature(float[] vector)
        => string.Join(",", vector.Take(SignatureLength));

    private static void KillProcess(int pid)
    {
        using var process = Process.GetProcessById(pid);
        process.Kill(entireProcessTree: true);
        process.WaitForExit(KillWaitMs);
    }

    private static void WritePng(string path, int width, int height, int seed)
    {
        var pixels = new byte[width * height * 3];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)((i * 13 + seed * 29) % 256);
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private enum FakeBehavior
    {
        Respond,
        Hang,
        Die,
        Hold,
        Reverse,
    }

    private sealed class FakeEngineFactory
    {
        private readonly Func<int, FakeBehavior> _behavior;
        private int _launched;
        private int _peakInFlight;
        private int _received;

        public FakeEngineFactory(Func<int, FakeBehavior> behavior) => _behavior = behavior;

        public int LaunchCount => Volatile.Read(ref _launched);

        public IEngineProcess? Last { get; private set; }

        public ManualResetEventSlim Release { get; } = new(false);

        public int PeakInFlight => Volatile.Read(ref _peakInFlight);

        public int Received => Volatile.Read(ref _received);

        public IEngineProcess Create(EngineOptions options)
        {
            var index = Interlocked.Increment(ref _launched) - 1;
            var process = new FakeEngineProcess(_behavior(index), this, FakeProcessIdBase + index);
            Last = process;
            return process;
        }

        public void NoteInFlight(int current)
        {
            int observed;
            do
            {
                observed = Volatile.Read(ref _peakInFlight);
                if (current <= observed)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _peakInFlight, current, observed) != observed);
        }

        public void NoteReceived() => Interlocked.Increment(ref _received);
    }

    private sealed class FakeEngineProcess : IEngineProcess
    {
        private readonly BlockingCollection<string> _output = new();
        private readonly BlockingCollection<string> _error = new();
        private readonly BlockingCollection<string> _input = new();
        private readonly ManualResetEventSlim _exited = new();
        private readonly List<RequestInfo> _held = new();
        private readonly FakeBehavior _behavior;
        private readonly FakeEngineFactory _factory;
        private int _inFlight;

        public FakeEngineProcess(FakeBehavior behavior, FakeEngineFactory factory, int processId)
        {
            _behavior = behavior;
            _factory = factory;
            ProcessId = processId;
            Input = new LineWriter(line =>
            {
                if (!_exited.IsSet)
                {
                    _input.Add(line);
                }
            });
            Output = new LineReader(_output);
            Error = new LineReader(_error);
            _ = Task.Run(Worker);
        }

        public int ProcessId { get; }

        public TextWriter Input { get; }

        public TextReader Output { get; }

        public TextReader Error { get; }

        public bool HasExited => _exited.IsSet;

        public void Kill() => Die();

        public bool WaitForExit(int milliseconds) => _exited.Wait(milliseconds);

        public void Dispose() => Die();

        private void Worker()
        {
            try
            {
                foreach (var line in _input.GetConsumingEnumerable())
                {
                    if (_exited.IsSet)
                    {
                        break;
                    }

                    HandleLine(line);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // El proceso simulado termina.
            }
        }

        private void HandleLine(string line)
        {
            if (!TryParse(line, out var request))
            {
                return;
            }

            switch (_behavior)
            {
                case FakeBehavior.Hang:
                    return;
                case FakeBehavior.Die:
                    Die();
                    return;
                case FakeBehavior.Hold:
                    _ = Task.Run(() => HoldAndRespond(request));
                    return;
                case FakeBehavior.Reverse:
                    _held.Add(request);
                    if (_held.Count >= 2)
                    {
                        var first = _held[0];
                        var second = _held[1];
                        _held.Clear();
                        Respond(second);
                        Respond(first);
                    }

                    return;
                default:
                    Respond(request);
                    return;
            }
        }

        private void HoldAndRespond(RequestInfo request)
        {
            var inFlight = Interlocked.Increment(ref _inFlight);
            _factory.NoteInFlight(inFlight);
            _factory.NoteReceived();
            try
            {
                _factory.Release.Wait(WaitTimeoutMs);
                Respond(request);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private void Respond(RequestInfo request)
        {
            EngineResponse response = request.Op switch
            {
                "info" => new InfoResponse(request.Id, "fake-faces", "fake-clip", "CPU", WireCodec.ProtocolVersion),
                "faces" => new FacesResponse(request.Id, []),
                "embedFaces" => new EmbedFacesResponse(request.Id, []),
                "imageVector" => new VectorResponse(request.Id, VectorForText(request.Text ?? string.Empty)),
                "textVector" => new VectorResponse(request.Id, VectorForText(request.Text ?? string.Empty)),
                "shutdown" => new ShutdownResponse(request.Id),
                _ => new ErrorResponse(request.Id, $"op desconocida: {request.Op}"),
            };

            try
            {
                _output.Add(WireCodec.EncodeResponse(response));
            }
            catch (InvalidOperationException)
            {
                // El proceso ya terminó.
            }

            if (request.Op == "shutdown")
            {
                Die();
            }
        }

        private static bool TryParse(string line, out RequestInfo request)
        {
            request = default;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                var id = root.GetProperty("id").GetInt64();
                var op = root.GetProperty("op").GetString()!;
                var text = root.TryGetProperty("text", out var textProperty) ? textProperty.GetString() : null;
                request = new RequestInfo(id, op, text);
                return true;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return false;
            }
        }

        private static float[] VectorForText(string text)
        {
            var vector = new float[VectorDimension];
            vector[0] = text.Length;
            return vector;
        }

        private void Die()
        {
            if (_exited.IsSet)
            {
                return;
            }

            _exited.Set();
            _output.CompleteAdding();
            _error.CompleteAdding();
            _input.CompleteAdding();
        }

        private readonly record struct RequestInfo(long Id, string Op, string? Text);
    }

    private sealed class LineWriter : TextWriter
    {
        private readonly Action<string> _onLine;

        public LineWriter(Action<string> onLine) => _onLine = onLine;

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
        }

        public override void WriteLine(string? value) => _onLine(value ?? string.Empty);

        public override void Flush()
        {
        }
    }

    private sealed class LineReader : TextReader
    {
        private readonly BlockingCollection<string> _lines;

        public LineReader(BlockingCollection<string> lines) => _lines = lines;

        public override string? ReadLine()
        {
            try
            {
                return _lines.TryTake(out var line, Timeout.Infinite) ? line : null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        public override Task<string?> ReadLineAsync() => Task.FromResult(ReadLine());
    }
}
