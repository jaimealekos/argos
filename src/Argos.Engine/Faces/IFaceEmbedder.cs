using Argos.Engine.Imaging;

namespace Argos.Engine.Faces;

/// <summary>Codificador de caras alineadas. Punto de sustitución del impl real (ArcFace).</summary>
public interface IFaceEmbedder : IDisposable
{
    string Id { get; }

    int Dim { get; }

    int InputSize { get; }

    float[] Embed(Bgr24Image alignedFace);
}
