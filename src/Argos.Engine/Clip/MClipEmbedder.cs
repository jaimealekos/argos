using System.IO;
using Argos.Engine.Imaging;
using Argos.Engine.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Argos.Engine.Clip;

/// <summary>
/// Codificador imagen-texto M-CLIP (vision.onnx + text.onnx). Ambas salidas se normalizan L2.
/// </summary>
public sealed class MClipEmbedder : IImageTextEmbedder
{
    private readonly InferenceSession _vision;
    private readonly InferenceSession _text;
    private readonly string _visionInput;
    private readonly string _textIds;
    private readonly string _textMask;
    private readonly float[] _mean;
    private readonly float[] _std;
    private readonly float _scale;
    private readonly int _maxTokens;
    private readonly int _inputSize;
    private readonly WordPieceTokenizer _tokenizer;
    private readonly object _visionLock = new();
    private readonly object _textLock = new();

    internal MClipEmbedder(ModelManifest manifest, string modelsDir, SessionFactory factory)
    {
        Id = manifest.Id;
        _mean = manifest.Mean;
        _std = manifest.Std;
        _scale = manifest.Scale <= 0 ? 1f : manifest.Scale;
        _maxTokens = manifest.MaxTokens;
        _inputSize = manifest.InputSize > 0 ? manifest.InputSize : 224;

        var dir = Path.Combine(modelsDir, manifest.Id);
        var visionPath = Path.Combine(dir, manifest.VisionFile ?? throw new ModelLoadException($"El modelo '{manifest.Id}' no declara 'visionFile'."));
        var textPath = Path.Combine(dir, manifest.TextFile ?? throw new ModelLoadException($"El modelo '{manifest.Id}' no declara 'textFile'."));
        var tokenizerPath = Path.Combine(dir, manifest.TokenizerFile ?? throw new ModelLoadException($"El modelo '{manifest.Id}' no declara 'tokenizerFile'."));

        foreach (var path in new[] { visionPath, textPath, tokenizerPath })
        {
            if (!File.Exists(path))
            {
                throw new ModelLoadException($"No se encuentra el modelo '{manifest.Id}' en '{path}'.");
            }
        }

        _tokenizer = new WordPieceTokenizer(tokenizerPath);
        _vision = factory.Create(manifest.Id, visionPath);
        _text = factory.Create(manifest.Id, textPath);
        _visionInput = _vision.InputMetadata.Keys.First();
        var textInputs = _text.InputMetadata.Keys.ToArray();
        _textIds = textInputs[0];
        _textMask = textInputs.Length > 1 ? textInputs[1] : textInputs[0];
    }

    public string Id { get; }

    public float[] EmbedImage(Bgr24Image img)
    {
        var data = PreprocessImage(img, _mean, _std, _scale, _inputSize);
        var tensor = new DenseTensor<float>([1, 3, _inputSize, _inputSize]);
        data.CopyTo(tensor.Buffer.Span);

        float[] vector;
        lock (_visionLock)
        {
            using var results = _vision.Run([NamedOnnxValue.CreateFromTensor(_visionInput, tensor)]);
            vector = results[0].AsTensor<float>().ToArray();
        }

        return VectorMath.NormalizeL2(vector);
    }

    public float[] EmbedText(string text)
    {
        var ids = _tokenizer.Encode(text, _maxTokens);
        var idsTensor = new DenseTensor<long>([1, ids.Length]);
        var maskTensor = new DenseTensor<long>([1, ids.Length]);
        for (var i = 0; i < ids.Length; i++)
        {
            idsTensor.Buffer.Span[i] = ids[i];
            maskTensor.Buffer.Span[i] = 1;
        }

        float[] vector;
        lock (_textLock)
        {
            using var results = _text.Run(
            [
                NamedOnnxValue.CreateFromTensor(_textIds, idsTensor),
                NamedOnnxValue.CreateFromTensor(_textMask, maskTensor),
            ]);
            vector = results[0].AsTensor<float>().ToArray();
        }

        return VectorMath.NormalizeL2(vector);
    }

    public void Dispose()
    {
        _vision.Dispose();
        _text.Dispose();
    }

    /// <summary>
    /// Preprocesado de visión: escala el lado corto a <paramref name="inputSize"/>, recorte
    /// central, <c>p/scale</c>, resta <c>mean</c> y divide por <c>std</c>, en orden RGB y CHW.
    /// </summary>
    internal static float[] PreprocessImage(Bgr24Image img, float[] mean, float[] std, float scale, int inputSize = 224)
    {
        var shortSide = Math.Min(img.Width, img.Height);
        var resized = shortSide == inputSize ? img : ResizeShortSide(img, inputSize);
        var left = (resized.Width - inputSize) / 2;
        var top = (resized.Height - inputSize) / 2;

        var data = new float[3 * inputSize * inputSize];
        var sample = new byte[3];
        for (var y = 0; y < inputSize; y++)
        {
            for (var x = 0; x < inputSize; x++)
            {
                EngineImage.SampleBilinear(resized, left + x, top + y, sample);
                var pixel = y * inputSize + x;
                data[pixel] = (sample[2] / scale - mean[0]) / std[0];
                data[inputSize * inputSize + pixel] = (sample[1] / scale - mean[1]) / std[1];
                data[2 * inputSize * inputSize + pixel] = (sample[0] / scale - mean[2]) / std[2];
            }
        }

        return data;
    }

    private static Bgr24Image ResizeShortSide(Bgr24Image img, int target)
    {
        var factor = (double)target / Math.Min(img.Width, img.Height);
        // Pillow trunca el lado largo resultado en vez de redondearlo.
        var width = Math.Max(target, (int)(img.Width * factor));
        var height = Math.Max(target, (int)(img.Height * factor));
        return EngineImage.ResizeHighQuality(img, width, height);
    }
}
