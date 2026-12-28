using System.IO;
using System.Threading.Channels;
using Argos.Engine.Faces;
using Argos.Engine.Imaging;
using Argos.Engine.Models;
using Argos.Engine.Protocol;

namespace Argos.Engine;

/// <summary>
/// Lee peticiones de stdin en un hilo, las reparte entre <c>--threads</c> trabajadores y
/// escribe una respuesta por línea en stdout. Un error en una petición no termina el proceso.
/// </summary>
public sealed class EngineHost
{
    private const int MaxDecodeLongSide = 2048;

    // Ampliación de la región al redecodificar a resolución completa (30 %).
    private const double RegionMargin = 0.30;

    private readonly ModelCatalog _models;
    private readonly int _threads;
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly TaskCompletionSource _shutdown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _writeLock = new();

    public EngineHost(ModelCatalog models, int threads, TextReader input, TextWriter output)
    {
        _models = models;
        _threads = Math.Max(1, threads);
        _input = input;
        _output = output;
    }

    /// <summary>Atiende peticiones hasta recibir <c>shutdown</c> o hasta que se cierre stdin.</summary>
    public void Run()
    {
        var reader = Task.Run(ReadLoop);
        var workers = Enumerable.Range(0, _threads).Select(_ => Task.Run(WorkerLoop)).ToArray();
        Task.WaitAny(reader, _shutdown.Task);
        _queue.Writer.TryComplete();
        Task.WaitAll(workers);
    }

    private void ReadLoop()
    {
        while (_input.ReadLine() is { } line)
        {
            if (_shutdown.Task.IsCompleted)
            {
                break;
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                _queue.Writer.TryWrite(line);
            }
        }
    }

    private async Task WorkerLoop()
    {
        await foreach (var line in _queue.Reader.ReadAllAsync())
        {
            try
            {
                HandleLine(line);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Write(new ErrorResponse(0, ex.Message));
            }
        }
    }

    private void HandleLine(string line)
    {
        EngineRequest request;
        try
        {
            request = WireCodec.DecodeRequest(line);
        }
        catch (ProtocolException ex)
        {
            Write(new ErrorResponse(0, ex.Message));
            return;
        }

        Write(Handle(request));
        if (request is ShutdownRequest)
        {
            _shutdown.TrySetResult();
        }
    }

    private EngineResponse Handle(EngineRequest request)
    {
        try
        {
            return request switch
            {
                InfoRequest r => new InfoResponse(r.Id, _models.FaceModelId, _models.ImageTextModelId, _models.Device, WireCodec.ProtocolVersion),
                FacesRequest r => HandleFaces(r),
                EmbedFacesRequest r => HandleEmbedFaces(r),
                ImageVectorRequest r => new VectorResponse(r.Id, EmbedImage(r.Path, r.Orientation)),
                TextVectorRequest r => new VectorResponse(r.Id, EmbedText(r.Text)),
                ShutdownRequest r => new ShutdownResponse(r.Id),
                _ => new ErrorResponse(request.Id, "Operación no soportada."),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ErrorResponse(request.Id, ex.Message);
        }
    }

    private FacesResponse HandleFaces(FacesRequest request)
    {
        var img = EngineImage.Load(request.Path, request.Orientation, MaxDecodeLongSide);
        var inputSize = _models.FaceEmbedder.InputSize;
        var detected = new List<DetectedFace>();
        foreach (var face in _models.FaceDetector.Detect(img))
        {
            var width = face.X2 - face.X1;
            var height = face.Y2 - face.Y1;
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            if (request.MinFacePx > 0 && Math.Max(width, height) < request.MinFacePx)
            {
                continue;
            }

            var (alignSource, landmarks) = PrepareAlignment(request.Path, request.Orientation, img, face, width, height, inputSize);
            var aligned = FaceAligner.Align(alignSource, landmarks, inputSize);
            var rect = new WireRect(face.X1 / img.Width, face.Y1 / img.Height, width / img.Width, height / img.Height);
            detected.Add(new DetectedFace(
                rect,
                face.Score,
                NormalizeLandmarks(face.Landmarks, img),
                _models.FaceEmbedder.Embed(aligned),
                EngineImage.CropFaceJpeg(img, face.X1, face.Y1, face.X2, face.Y2)));
        }

        return new FacesResponse(request.Id, detected);
    }

    // Si la cara es pequeña en la imagen reducida, redecodifica la región a resolución
    // completa (ampliada un 30 %) antes de alinear, como pide el contrato.
    internal static (Bgr24Image Source, double[] Landmarks) PrepareAlignment(
        string path,
        int orientation,
        Bgr24Image reduced,
        RawFace face,
        float width,
        float height,
        int inputSize)
    {
        var landmarks = ToDoubles(face.Landmarks);
        if (Math.Max(width, height) >= inputSize)
        {
            return (reduced, landmarks);
        }

        var full = EngineImage.OrientedSize(path, orientation);
        var scaleX = (double)full.Width / reduced.Width;
        var scaleY = (double)full.Height / reduced.Height;
        if (scaleX <= 1.0001 && scaleY <= 1.0001)
        {
            return (reduced, landmarks);
        }

        var fullWidth = width * scaleX;
        var fullHeight = height * scaleY;
        var regionWidth = Math.Max(1, (int)Math.Round(fullWidth * (1 + RegionMargin)));
        var regionHeight = Math.Max(1, (int)Math.Round(fullHeight * (1 + RegionMargin)));
        var centerX = (face.X1 + face.X2) / 2.0 * scaleX;
        var centerY = (face.Y1 + face.Y2) / 2.0 * scaleY;
        var x = (int)Math.Round(centerX - regionWidth / 2.0);
        var y = (int)Math.Round(centerY - regionHeight / 2.0);
        var region = EngineImage.LoadRegion(path, orientation, x, y, regionWidth, regionHeight, out var actualX, out var actualY);
        for (var i = 0; i < landmarks.Length; i++)
        {
            landmarks[i] = i % 2 == 0
                ? face.Landmarks[i] * scaleX - actualX
                : face.Landmarks[i] * scaleY - actualY;
        }

        return (region, landmarks);
    }

    private EmbedFacesResponse HandleEmbedFaces(EmbedFacesRequest request)
    {
        var img = EngineImage.Load(request.Path, request.Orientation, MaxDecodeLongSide);
        var items = new List<EmbeddedFace>();
        foreach (var rect in request.Rects)
        {
            var x = rect.X * img.Width;
            var y = rect.Y * img.Height;
            var width = rect.W * img.Width;
            var height = rect.H * img.Height;
            if (width <= 0 || height <= 0 || x + width <= 0 || y + height <= 0 || x >= img.Width || y >= img.Height)
            {
                items.Add(new EmbeddedFace(null, null));
                continue;
            }

            var face = DetectBestMatch(img, x, y, width, height);
            var aligned = face is null
                ? FaceAligner.AlignRegion(img, new RawFace((float)x, (float)y, (float)(x + width), (float)(y + height), 0f, []), _models.FaceEmbedder.InputSize)
                : FaceAligner.Align(img, ToDoubles(face.Landmarks), _models.FaceEmbedder.InputSize);
            items.Add(new EmbeddedFace(
                _models.FaceEmbedder.Embed(aligned),
                EngineImage.CropFaceJpeg(img, x, y, x + width, y + height)));
        }

        return new EmbedFacesResponse(request.Id, items);
    }

    private RawFace? DetectBestMatch(Bgr24Image img, double x, double y, double width, double height)
    {
        var expandedWidth = (int)Math.Round(width * 1.6);
        var expandedHeight = (int)Math.Round(height * 1.6);
        var regionX = (int)Math.Round(x + width / 2 - expandedWidth / 2.0);
        var regionY = (int)Math.Round(y + height / 2 - expandedHeight / 2.0);
        var region = EngineImage.Crop(img, regionX, regionY, Math.Max(1, expandedWidth), Math.Max(1, expandedHeight));

        RawFace? best = null;
        var bestIou = 0.0;
        var known = new RawFace((float)x, (float)y, (float)(x + width), (float)(y + height), 0f, []);
        foreach (var face in _models.FaceDetector.DetectRegion(region))
        {
            var mapped = OffsetFace(face, regionX, regionY);
            var iou = ScrfdDetector.IntersectionOverUnion(mapped, known);
            if (iou > bestIou)
            {
                bestIou = iou;
                best = mapped;
            }
        }

        return bestIou >= 0.3 ? best : null;
    }

    /// <summary>Desplaza caja y puntos de una cara (coordenadas de una región recortada).</summary>
    internal static RawFace OffsetFace(RawFace face, int offsetX, int offsetY)
    {
        var landmarks = new float[face.Landmarks.Length];
        for (var i = 0; i < landmarks.Length; i++)
        {
            landmarks[i] = face.Landmarks[i] + (i % 2 == 0 ? offsetX : offsetY);
        }

        return face with
        {
            X1 = face.X1 + offsetX,
            Y1 = face.Y1 + offsetY,
            X2 = face.X2 + offsetX,
            Y2 = face.Y2 + offsetY,
            Landmarks = landmarks,
        };
    }

    private float[] EmbedImage(string path, int orientation)
    {
        var imageText = _models.ImageText ?? throw new InvalidOperationException("No hay modelo de imagen-texto configurado.");
        var img = EngineImage.Load(path, orientation, MaxDecodeLongSide);
        return imageText.EmbedImage(img);
    }

    private float[] EmbedText(string text)
    {
        var imageText = _models.ImageText ?? throw new InvalidOperationException("No hay modelo de imagen-texto configurado.");
        return imageText.EmbedText(text);
    }

    private void Write(EngineResponse response)
    {
        lock (_writeLock)
        {
            _output.WriteLine(WireCodec.EncodeResponse(response));
            _output.Flush();
        }
    }

    private static double[] NormalizeLandmarks(float[] landmarks, Bgr24Image img)
    {
        var normalized = new double[landmarks.Length];
        for (var i = 0; i < landmarks.Length; i++)
        {
            normalized[i] = i % 2 == 0 ? landmarks[i] / img.Width : landmarks[i] / img.Height;
        }

        return normalized;
    }

    private static double[] ToDoubles(float[] values)
    {
        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            result[i] = values[i];
        }

        return result;
    }
}
