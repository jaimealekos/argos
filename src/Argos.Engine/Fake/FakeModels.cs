using System.IO;
using System.Security.Cryptography;
using System.Text;
using Argos.Engine.Clip;
using Argos.Engine.Faces;
using Argos.Engine.Imaging;

namespace Argos.Engine.Fake;

/// <summary>
/// Modelos falsos deterministas (sin ONNX). Los vectores derivan del nombre de fichero
/// (sin extensión, hasta el primer '_') o del texto, con la misma función, de modo que
/// <c>textVector("playa")</c> coincide con <c>imageVector("playa_3.jpg")</c>.
/// </summary>
public static class FakeModels
{
    private const int Dimension = 512;

    /// <summary>Vector determinista de 512 floats normalizado L2 a partir de una clave.</summary>
    public static float[] VectorForKey(string key)
    {
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes("argos-fake:" + key));
        var state = BitConverter.ToUInt64(seed, 0) ^ BitConverter.ToUInt64(seed, 8) ^ 0x9E3779B97F4A7C15UL;
        if (state == 0)
        {
            state = 0x123456789ABCDEFUL;
        }

        var vector = new float[Dimension];
        for (var i = 0; i < Dimension; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            vector[i] = (state >> 40) / (float)(1 << 24) * 2f - 1f;
        }

        return VectorMath.NormalizeL2(vector);
    }

    /// <summary>Nombre de fichero sin extensión hasta el primer '_'.</summary>
    internal static string KeyFromPath(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var underscore = name.IndexOf('_');
        return underscore >= 0 ? name[..underscore] : name;
    }
}

/// <summary>Detector falso: una cara por imagen, centrada.</summary>
public sealed class FakeFaceDetector : IFaceDetector
{
    public string Id => "fake-faces";

    public IReadOnlyList<RawFace> DetectRegion(Bgr24Image region) => Detect(region);

    public IReadOnlyList<RawFace> Detect(Bgr24Image img)
    {
        var x1 = (float)(img.Width * 0.4);
        var y1 = (float)(img.Height * 0.3);
        var width = (float)(img.Width * 0.2);
        var height = (float)(img.Height * 0.3);
        float[] relativeX = [0.30f, 0.70f, 0.50f, 0.38f, 0.62f];
        float[] relativeY = [0.35f, 0.35f, 0.55f, 0.72f, 0.72f];
        var landmarks = new float[10];
        for (var i = 0; i < 5; i++)
        {
            landmarks[i * 2] = x1 + relativeX[i] * width;
            landmarks[i * 2 + 1] = y1 + relativeY[i] * height;
        }

        return [new RawFace(x1, y1, x1 + width, y1 + height, 0.99f, landmarks)];
    }

    public void Dispose()
    {
    }
}

/// <summary>Codificador falso: vector derivado del nombre de fichero de la cara alineada.</summary>
public sealed class FakeFaceEmbedder : IFaceEmbedder
{
    public string Id => "fake-arcface";

    public int Dim => 512;

    public int InputSize => 112;

    public float[] Embed(Bgr24Image alignedFace)
        => FakeModels.VectorForKey(FakeModels.KeyFromPath(alignedFace.Source ?? string.Empty));

    public void Dispose()
    {
    }
}

/// <summary>Imagen-texto falso: vectores derivados del nombre de fichero o del texto.</summary>
public sealed class FakeImageTextEmbedder : IImageTextEmbedder
{
    public string Id => "fake-clip";

    public float[] EmbedImage(Bgr24Image img)
        => FakeModels.VectorForKey(FakeModels.KeyFromPath(img.Source ?? string.Empty));

    public float[] EmbedText(string text) => FakeModels.VectorForKey(text);

    public void Dispose()
    {
    }
}
