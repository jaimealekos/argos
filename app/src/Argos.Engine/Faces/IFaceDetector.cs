using Argos.Engine.Imaging;

namespace Argos.Engine.Faces;

/// <summary>Cara cruda detectada: caja y 5 puntos (x,y) en píxeles de la imagen orientada.</summary>
public sealed record RawFace(float X1, float Y1, float X2, float Y2, float Score, float[] Landmarks);

/// <summary>Detector de caras. Punto de sustitución del impl real (SCRFD) por otro modelo.</summary>
public interface IFaceDetector : IDisposable
{
    string Id { get; }

    IReadOnlyList<RawFace> Detect(Bgr24Image img);

    /// <summary>Detecta dentro del recorte de una cara ya conocida (para sacar sus puntos).</summary>
    IReadOnlyList<RawFace> DetectRegion(Bgr24Image region);
}
