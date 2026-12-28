using System.IO;
using Argos.Engine.Imaging;
using Argos.Engine.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Argos.Engine.Faces;

/// <summary>
/// Codificador de caras ArcFace (w600k_r50.onnx): entrada 112×112 RGB normalizada
/// (p-127.5)/127.5, salida de 512 floats normalizados L2.
/// </summary>
public sealed class ArcFaceEmbedder : IFaceEmbedder
{
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly float[] _mean;
    private readonly float[] _std;
    private readonly object _lock = new();

    internal ArcFaceEmbedder(ModelManifest manifest, string modelsDir, SessionFactory factory)
    {
        Id = manifest.Id;
        Dim = manifest.Dim;
        InputSize = manifest.InputSize;
        _mean = manifest.Mean;
        _std = manifest.Std;

        var path = Path.Combine(modelsDir, manifest.Id, manifest.File ?? throw new ModelLoadException($"El modelo '{manifest.Id}' no declara 'file'."));
        if (!File.Exists(path))
        {
            throw new ModelLoadException($"No se encuentra el modelo '{manifest.Id}' en '{path}'.");
        }

        _session = factory.Create(manifest.Id, path);
        _inputName = _session.InputMetadata.Keys.First();
    }

    public string Id { get; }

    public int Dim { get; }

    public int InputSize { get; }

    public float[] Embed(Bgr24Image alignedFace)
    {
        var data = ToChwRgb(alignedFace, InputSize, _mean, _std);
        var tensor = new DenseTensor<float>([1, 3, InputSize, InputSize]);
        data.CopyTo(tensor.Buffer.Span);

        float[] vector;
        lock (_lock)
        {
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_inputName, tensor)]);
            vector = results[0].AsTensor<float>().ToArray();
        }

        return VectorMath.NormalizeL2(vector);
    }

    public void Dispose() => _session.Dispose();

    private static float[] ToChwRgb(Bgr24Image img, int size, float[] mean, float[] std)
    {
        var resized = img.Width == size && img.Height == size ? img : EngineImage.Resize(img, size, size);
        var data = new float[3 * size * size];
        var sample = new byte[3];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                EngineImage.SampleBilinear(resized, x, y, sample);
                var pixel = y * size + x;
                data[pixel] = (sample[2] - mean[0]) / std[0];
                data[size * size + pixel] = (sample[1] - mean[1]) / std[1];
                data[2 * size * size + pixel] = (sample[0] - mean[2]) / std[2];
            }
        }

        return data;
    }
}
