using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Scanning;
using Argos.Core.Tests.Imaging;
using Argos.Engine.Protocol;

namespace Argos.Core.Tests.Analysis;

/// <summary>Colección temporal con sesión abierta y JPG sintéticos para las pruebas de análisis.</summary>
internal sealed class AnalysisTemp : IDisposable
{
    private AnalysisTemp(string root, CollectionSession session)
    {
        Root = root;
        Session = session;
    }

    public string Root { get; }

    public CollectionSession Session { get; }

    public static AnalysisTemp Create()
    {
        string root = Path.Combine(Path.GetTempPath(), "argos-analysis-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new AnalysisTemp(root, CollectionSession.Open(root));
    }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public void WriteJpeg(string rel, int width = 40, int height = 30)
    {
        string full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Synthetic.WriteJpeg(full, width, height, 1, null);
    }

    public void WriteMany(string folder, int count)
    {
        Directory.CreateDirectory(PathOf(folder));
        byte[] jpeg = Synthetic.EncodeJpeg(40, 30, 1);
        for (int i = 0; i < count; i++)
            File.WriteAllBytes(PathOf($"{folder}/foto{i:D4}.jpg"), jpeg);
    }

    public Task<ScanReport> ScanAsync() => new CollectionScanner(Session).ScanAsync(null, CancellationToken.None);

    public long CountFaces()
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM faces;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public long CountFacesOfPhoto(long photoId)
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM faces WHERE photo_id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public long CountAnalysis(string task)
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM analysis WHERE task = $task;";
        cmd.Parameters.AddWithValue("$task", task);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public long CountCrops() => CountIn(Path.Combine(Session.ArgosDir, "faces.db"), "SELECT COUNT(*) FROM crops;");

    public long CountImageVectors() =>
        CountIn(Path.Combine(Session.ArgosDir, "vectors.db"), "SELECT COUNT(*) FROM image_vectors;");

    private static long CountIn(string databasePath, string sql)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
        };
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(builder.ToString());
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public void Dispose()
    {
        try
        {
            Session.Dispose();
        }
        catch (Exception)
        {
            // Cerrar la sesión no debe hacer fallar la prueba.
        }

        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
    }
}

/// <summary>Genera recortes de cara nítidos y desenfocados para las pruebas de nitidez.</summary>
internal static class SharpnessImages
{
    public static byte[] SharpJpeg(int size = 96, int cell = 4) => EncodeGrayJpeg(Checkerboard(size, cell), size);

    public static byte[] BlurredJpeg(int size = 96, int cell = 4, int radius = 4)
        => EncodeGrayJpeg(BoxBlur(Checkerboard(size, cell), size, radius), size);

    private static byte[] Checkerboard(int size, int cell)
    {
        var pixels = new byte[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                pixels[y * size + x] = ((x / cell + y / cell) % 2 == 0) ? (byte)0 : (byte)255;
        }
        return pixels;
    }

    private static byte[] BoxBlur(byte[] source, int size, int radius)
    {
        var result = new byte[source.Length];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int sum = 0;
                int count = 0;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= size)
                        continue;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= size)
                            continue;
                        sum += source[ny * size + nx];
                        count++;
                    }
                }
                result[y * size + x] = (byte)(sum / count);
            }
        }
        return result;
    }

    private static byte[] EncodeGrayJpeg(byte[] gray, int size)
    {
        var bgr = new byte[size * size * 3];
        for (int i = 0; i < gray.Length; i++)
        {
            byte value = gray[i];
            bgr[i * 3] = value;
            bgr[i * 3 + 1] = value;
            bgr[i * 3 + 2] = value;
        }

        BitmapSource bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr24, null, bgr, size * 3);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>Motor simulado que responde rectángulos deterministas y permite fallar, retener o retrasar peticiones.</summary>
internal sealed class FakeEngineHost : IAsyncDisposable
{
    public const string FaceModel = "fake-faces";
    public const string ContentModel = "fake-clip";
    public const int VectorDimension = 512;

    private readonly FakeEngineFactory _factory;

    public FakeEngineHost(Func<string, bool>? shouldFail = null, bool holdAll = false, int? holdAfterFaces = null,
        double detScore = 0.9, bool blurryCrop = false, string? contentModel = ContentModel, int delayMs = 0)
    {
        _factory = new FakeEngineFactory(shouldFail, holdAll, holdAfterFaces, detScore, blurryCrop, contentModel, delayMs);
        Client = new EngineClient(new EngineOptions("fake-engine", string.Empty), _factory.Create);
    }

    public EngineClient Client { get; }

    /// <summary>Peticiones de caras recibidas por el motor simulado.</summary>
    public int FaceRequests => _factory.FaceRequests;

    /// <summary>Último <c>MinFacePx</c> recibido en una petición de caras.</summary>
    public int LastMinFacePx => _factory.LastMinFacePx;

    public Task<bool> WaitForFirstFace(TimeSpan timeout) => _factory.WaitForFirstFace(timeout);

    public Task<bool> WaitForHeldFace(TimeSpan timeout) => _factory.WaitForHeldFace(timeout);

    public void Release() => _factory.Release();

    public ValueTask DisposeAsync() => Client.DisposeAsync();
}

/// <summary>Fábrica de procesos simulados; comparte estado entre las peticiones de una prueba.</summary>
internal sealed class FakeEngineFactory
{
    public const double DefaultDetScore = 0.9;

    private readonly Func<string, bool>? _shouldFail;
    private readonly bool _holdAll;
    private readonly int? _holdAfterFaces;
    private readonly ManualResetEventSlim _release = new(false);
    private readonly TaskCompletionSource _firstFace = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _heldFace = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _faceCount;
    private int _lastMinFacePx;

    public FakeEngineFactory(Func<string, bool>? shouldFail, bool holdAll, int? holdAfterFaces,
        double detScore, bool blurryCrop, string? contentModel, int delayMs)
    {
        _shouldFail = shouldFail;
        _holdAll = holdAll;
        _holdAfterFaces = holdAfterFaces;
        DetScore = detScore;
        BlurryCrop = blurryCrop;
        ContentModel = contentModel;
        DelayMs = delayMs;
        if (!holdAll && holdAfterFaces is null)
            _release.Set();
    }

    public double DetScore { get; }

    public bool BlurryCrop { get; }

    public string? ContentModel { get; }

    public int DelayMs { get; }

    public int FaceRequests => Volatile.Read(ref _faceCount);

    public int LastMinFacePx => Volatile.Read(ref _lastMinFacePx);

    public IEngineProcess Create(EngineOptions options) => new FakeEngineProcess(this);

    public void Release() => _release.Set();

    public bool ShouldFail(string path) => _shouldFail?.Invoke(path) ?? false;

    internal void NoteFaceRequest(int minFacePx)
    {
        int count = Interlocked.Increment(ref _faceCount);
        Volatile.Write(ref _lastMinFacePx, minFacePx);
        _firstFace.TrySetResult();
        if (_holdAll || (_holdAfterFaces is int limit && count > limit))
            _heldFace.TrySetResult();
    }

    internal bool ShouldHoldFace()
    {
        int count = Volatile.Read(ref _faceCount);
        return _holdAll || (_holdAfterFaces is int limit && count > limit);
    }

    internal void Delay()
    {
        if (DelayMs > 0)
            Thread.Sleep(DelayMs);
    }

    internal void WaitRelease() => _release.Wait();

    public async Task<bool> WaitForFirstFace(TimeSpan timeout)
    {
        try
        {
            await _firstFace.Task.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public async Task<bool> WaitForHeldFace(TimeSpan timeout)
    {
        try
        {
            await _heldFace.Task.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}

/// <summary>Proceso simulado del motor: responde al protocolo sin ejecutable ni red.</summary>
internal sealed class FakeEngineProcess : IEngineProcess
{
    private static readonly WireRect DetectionRect = new(0.1, 0.1, 0.2, 0.2);
    private static readonly byte[] SharpCrop = SharpnessImages.SharpJpeg();
    private static readonly byte[] BlurredCrop = SharpnessImages.BlurredJpeg();
    private static readonly double[] Landmarks = new double[10];

    private readonly FakeEngineFactory _owner;
    private readonly BlockingCollection<string> _output = new();
    private readonly BlockingCollection<string> _error = new();
    private readonly BlockingCollection<string> _input = new();
    private readonly ManualResetEventSlim _exited = new();

    public FakeEngineProcess(FakeEngineFactory owner)
    {
        _owner = owner;
        ProcessId = Environment.ProcessId + 1;
        Input = new LineWriter(line =>
        {
            if (!_exited.IsSet)
                _input.Add(line);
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
            foreach (string line in _input.GetConsumingEnumerable())
            {
                if (_exited.IsSet)
                    break;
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
        if (!TryParse(line, out Request request))
            return;

        EngineResponse response = request.Op switch
        {
            "info" => new InfoResponse(request.Id, FakeEngineHost.FaceModel, _owner.ContentModel, "CPU",
                WireCodec.ProtocolVersion),
            "faces" => Faces(request),
            "embedFaces" => EmbedFaces(request),
            "imageVector" => ImageVector(request),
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
            Die();
    }

    private EngineResponse Faces(Request request)
    {
        if (_owner.ShouldFail(request.Path ?? string.Empty))
            return new ErrorResponse(request.Id, "no se pudo leer la imagen");

        _owner.NoteFaceRequest(request.MinFacePx);
        if (_owner.ShouldHoldFace())
        {
            _owner.WaitRelease();
            if (_exited.IsSet)
                return new ShutdownResponse(request.Id);
        }

        _owner.Delay();

        byte[] crop = _owner.BlurryCrop ? BlurredCrop : SharpCrop;
        var faces = new List<DetectedFace>
        {
            new(DetectionRect, _owner.DetScore, Landmarks, Vector(), crop),
        };
        return new FacesResponse(request.Id, faces);
    }

    private EngineResponse EmbedFaces(Request request)
    {
        if (_owner.DelayMs > 0)
            Thread.Sleep(_owner.DelayMs);

        var items = new List<EmbeddedFace>();
        for (int i = 0; i < request.RectCount; i++)
            items.Add(new EmbeddedFace(Vector(), SharpCrop));
        return new EmbedFacesResponse(request.Id, items);
    }

    private EngineResponse ImageVector(Request request)
    {
        if (_owner.ShouldFail(request.Path ?? string.Empty))
            return new ErrorResponse(request.Id, "no se pudo leer la imagen");

        if (_owner.DelayMs > 0)
            Thread.Sleep(_owner.DelayMs);

        return new VectorResponse(request.Id, Vector());
    }

    private static float[] Vector()
    {
        var vector = new float[FakeEngineHost.VectorDimension];
        vector[0] = 1f;
        return vector;
    }

    private static bool TryParse(string line, out Request request)
    {
        request = default;
        try
        {
            using var document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            long id = root.GetProperty("id").GetInt64();
            string op = root.GetProperty("op").GetString()!;
            string? path = root.TryGetProperty("path", out JsonElement pathElement) ? pathElement.GetString() : null;
            int rectCount = 0;
            if (root.TryGetProperty("rects", out JsonElement rects) && rects.ValueKind == JsonValueKind.Array)
                rectCount = rects.GetArrayLength();
            int minFacePx = root.TryGetProperty("minFacePx", out JsonElement minFacePxElement)
                ? minFacePxElement.GetInt32()
                : 0;
            request = new Request(id, op, path, rectCount, minFacePx);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    private void Die()
    {
        if (_exited.IsSet)
            return;
        _exited.Set();
        _output.CompleteAdding();
        _error.CompleteAdding();
        _input.CompleteAdding();
    }

    private readonly record struct Request(long Id, string Op, string? Path, int RectCount, int MinFacePx);
}

/// <summary>Escribe líneas en la entrada del proceso simulado.</summary>
internal sealed class LineWriter : TextWriter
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

/// <summary>Lee las líneas de salida del proceso simulado.</summary>
internal sealed class LineReader : TextReader
{
    private readonly BlockingCollection<string> _lines;

    public LineReader(BlockingCollection<string> lines) => _lines = lines;

    public override string? ReadLine()
    {
        try
        {
            return _lines.TryTake(out string? line, Timeout.Infinite) ? line : null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public override Task<string?> ReadLineAsync() => Task.FromResult(ReadLine());
}

/// <summary>Recoge los lotes notificados por PhotosAnalyzed.</summary>
internal sealed class BatchCollector
{
    private readonly List<long> _ids = new();
    private readonly List<int> _batches = new();

    public IReadOnlyList<long> Ids
    {
        get
        {
            lock (_ids)
                return _ids.ToArray();
        }
    }

    public IReadOnlyList<int> Batches
    {
        get
        {
            lock (_ids)
                return _batches.ToArray();
        }
    }

    public void OnAnalyzed(object? sender, IReadOnlyCollection<long> ids)
    {
        lock (_ids)
        {
            _ids.AddRange(ids);
            _batches.Add(ids.Count);
        }
    }
}

/// <summary>Recoge los avisos de progreso para comprobar su frecuencia.</summary>
internal sealed class ProgressCollector
{
    private readonly List<AnalysisProgress> _items = new();

    public int Count
    {
        get
        {
            lock (_items)
                return _items.Count;
        }
    }

    public void OnProgress(object? sender, AnalysisProgress progress)
    {
        lock (_items)
            _items.Add(progress);
    }
}
