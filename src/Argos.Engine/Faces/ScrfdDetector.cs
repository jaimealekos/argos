using System.IO;
using Argos.Engine.Imaging;
using Argos.Engine.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Argos.Engine.Faces;

/// <summary>
/// Detector de caras SCRFD (det_10g.onnx). Escala la imagen a una entrada cuadrada con
/// relleno abajo/derecha, decodifica las rejillas de 3 strides, filtra por umbral y aplica NMS.
/// </summary>
public sealed class ScrfdDetector : IFaceDetector
{
    private static readonly int[] Strides = [8, 16, 32];

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly float[] _mean;
    private readonly float[] _std;
    private readonly float _scoreThreshold;
    private readonly float _nmsThreshold;
    private readonly int _inputSize;
    private readonly int _regionInputSize;
    private readonly object _lock = new();

    internal ScrfdDetector(ModelManifest manifest, string modelsDir, SessionFactory factory)
    {
        Id = manifest.Id;
        _inputSize = manifest.InputSize;
        _regionInputSize = manifest.RegionInputSize;
        _mean = manifest.Mean;
        _std = manifest.Std;
        _scoreThreshold = manifest.ScoreThreshold;
        _nmsThreshold = manifest.NmsThreshold;

        var path = Path.Combine(modelsDir, manifest.Id, manifest.File ?? throw new ModelLoadException($"El modelo '{manifest.Id}' no declara 'file'."));
        if (!File.Exists(path))
        {
            throw new ModelLoadException($"No se encuentra el modelo '{manifest.Id}' en '{path}'.");
        }

        _session = factory.Create(manifest.Id, path);
        _inputName = _session.InputMetadata.Keys.First();

        var outputLastDimensions = _session.OutputMetadata.Values.Select(metadata => metadata.Dimensions[^1]).ToArray();
        if (!HasExpectedOutputShapes(outputLastDimensions))
        {
            throw new ModelLoadException($"El modelo '{Id}' en '{path}' no tiene las 9 salidas esperadas de SCRFD ([N,1], [N,4], [N,10]).");
        }
    }

    /// <summary>Comprueba las formas de salida por índice: 0–2 → 1, 3–5 → 4, 6–8 → 10.</summary>
    internal static bool HasExpectedOutputShapes(IReadOnlyList<int> lastDimensions)
    {
        if (lastDimensions.Count != 9)
        {
            return false;
        }

        for (var i = 0; i < 9; i++)
        {
            var expected = i < 3 ? 1 : i < 6 ? 4 : 10;
            if (lastDimensions[i] != expected)
            {
                return false;
            }
        }

        return true;
    }

    public string Id { get; }

    public IReadOnlyList<RawFace> Detect(Bgr24Image img) => Detect(img, _inputSize);

    public IReadOnlyList<RawFace> DetectRegion(Bgr24Image region) => Detect(region, _regionInputSize);

    private IReadOnlyList<RawFace> Detect(Bgr24Image img, int inputSize)
    {
        var (input, scale) = Letterbox(img, inputSize, _mean, _std);
        var tensor = new DenseTensor<float>([1, 3, inputSize, inputSize]);
        input.CopyTo(tensor.Buffer.Span);

        float[][] outputs;
        lock (_lock)
        {
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, tensor)]);
            outputs = new float[9][];
            for (var i = 0; i < 9; i++)
            {
                outputs[i] = results[i].AsTensor<float>().ToArray();
            }
        }

        return DecodeOutputs(outputs, inputSize, _scoreThreshold, _nmsThreshold, scale);
    }

    public void Dispose() => _session.Dispose();

    /// <summary>
    /// Decodifica las 9 salidas del grafo (puntuaciones 0–2, cajas 3–5, puntos 6–8) a caras
    /// en píxeles de la imagen original, deshaciendo el reescalado.
    /// </summary>
    internal static IReadOnlyList<RawFace> DecodeOutputs(
        float[][] outputs,
        int inputSize,
        float scoreThreshold,
        float nmsThreshold,
        double scale)
    {
        var candidates = new List<RawFace>();
        for (var level = 0; level < Strides.Length; level++)
        {
            var stride = Strides[level];
            var gridWidth = inputSize / stride;
            var height = inputSize / stride;
            var count = gridWidth * height * 2;
            var scores = outputs[level];
            var boxes = outputs[3 + level];
            var keypoints = outputs[6 + level];

            for (var index = 0; index < count; index++)
            {
                var score = scores[index];
                if (score < scoreThreshold)
                {
                    continue;
                }

                var cell = index / 2;
                var cx = (cell % gridWidth) * stride;
                var cy = (cell / gridWidth) * stride;

                var x1 = (cx - boxes[index * 4] * stride) / scale;
                var y1 = (cy - boxes[index * 4 + 1] * stride) / scale;
                var x2 = (cx + boxes[index * 4 + 2] * stride) / scale;
                var y2 = (cy + boxes[index * 4 + 3] * stride) / scale;

                var landmarks = new float[10];
                for (var k = 0; k < 5; k++)
                {
                    landmarks[k * 2] = (float)((cx + keypoints[index * 10 + k * 2] * stride) / scale);
                    landmarks[k * 2 + 1] = (float)((cy + keypoints[index * 10 + k * 2 + 1] * stride) / scale);
                }

                candidates.Add(new RawFace((float)x1, (float)y1, (float)x2, (float)y2, score, landmarks));
            }
        }

        return NonMaximumSuppression(candidates, nmsThreshold);
    }

    internal static IReadOnlyList<RawFace> NonMaximumSuppression(List<RawFace> faces, float threshold)
    {
        faces.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<RawFace>();
        foreach (var candidate in faces)
        {
            var suppressed = false;
            foreach (var other in kept)
            {
                if (IntersectionOverUnion(candidate, other) > threshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    internal static double IntersectionOverUnion(RawFace a, RawFace b)
    {
        var interLeft = Math.Max(a.X1, b.X1);
        var interTop = Math.Max(a.Y1, b.Y1);
        var interRight = Math.Min(a.X2, b.X2);
        var interBottom = Math.Min(a.Y2, b.Y2);
        var interWidth = Math.Max(0, interRight - interLeft);
        var interHeight = Math.Max(0, interBottom - interTop);
        var intersection = interWidth * interHeight;
        var union = (a.X2 - a.X1) * (a.Y2 - a.Y1) + (b.X2 - b.X1) * (b.Y2 - b.Y1) - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    private static (float[] Data, double Scale) Letterbox(Bgr24Image img, int inputSize, float[] mean, float[] std)
    {
        var scale = (double)inputSize / Math.Max(img.Width, img.Height);
        var newWidth = Math.Max(1, (int)Math.Round(img.Width * scale));
        var newHeight = Math.Max(1, (int)Math.Round(img.Height * scale));
        var data = new float[3 * inputSize * inputSize];

        // El relleno abajo/derecha copia el valor normalizado del píxel 0.
        var padR = (img.Pixels[2] - mean[0]) / std[0];
        var padG = (img.Pixels[1] - mean[1]) / std[1];
        var padB = (img.Pixels[0] - mean[2]) / std[2];
        var plane = inputSize * inputSize;
        for (var i = 0; i < plane; i++)
        {
            data[i] = padR;
            data[plane + i] = padG;
            data[2 * plane + i] = padB;
        }

        var sample = new byte[3];
        for (var y = 0; y < newHeight; y++)
        {
            var sy = (y + 0.5) * img.Height / newHeight - 0.5;
            for (var x = 0; x < newWidth; x++)
            {
                var sx = (x + 0.5) * img.Width / newWidth - 0.5;
                EngineImage.SampleBilinear(img, sx, sy, sample);
                var pixel = y * inputSize + x;
                data[pixel] = (sample[2] - mean[0]) / std[0];
                data[plane + pixel] = (sample[1] - mean[1]) / std[1];
                data[2 * plane + pixel] = (sample[0] - mean[2]) / std[2];
            }
        }

        return (data, scale);
    }
}
