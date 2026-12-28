using Argos.Engine.Imaging;

namespace Argos.Engine.Clip;

/// <summary>Codificador imagen-texto. Punto de sustitución del impl real (M-CLIP).</summary>
public interface IImageTextEmbedder : IDisposable
{
    string Id { get; }

    float[] EmbedImage(Bgr24Image img);

    float[] EmbedText(string text);
}
