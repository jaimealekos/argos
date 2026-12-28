using Argos.Engine.Imaging;

namespace Argos.Engine.Faces;

/// <summary>
/// Alineación de caras por transformación de similitud (Umeyama sin reflexión) de los
/// 5 puntos detectados a la plantilla de ArcFace, con muestreo bilineal.
/// </summary>
public static class FaceAligner
{
    // Plantilla ArcFace 112×112: ojo izq, ojo der, nariz, comisura izq, comisura der.
    private static readonly double[,] Template =
    {
        { 38.2946, 51.6963 },
        { 73.5318, 51.5014 },
        { 56.0252, 71.7366 },
        { 41.5493, 92.3655 },
        { 70.7299, 92.2041 },
    };

    /// <summary>
    /// Alinea la cara a una imagen cuadrada de <paramref name="outSize"/> a partir de los
    /// 5 puntos (x,y) en píxeles de la imagen <paramref name="source"/>.
    /// </summary>
    public static Bgr24Image Align(Bgr24Image source, IReadOnlyList<double> landmarks, int outSize)
    {
        if (landmarks.Count < 10)
        {
            throw new ArgumentException("Se esperaban 5 puntos (10 valores) para alinear la cara.", nameof(landmarks));
        }

        var transform = ComputeTransform(landmarks, outSize);
        var a = transform[0];
        var b = transform[1];
        var tx = transform[2];
        var c = transform[3];
        var d = transform[4];
        var ty = transform[5];

        var det = a * d - b * c;
        if (Math.Abs(det) < 1e-12)
        {
            throw new InvalidOperationException("No se pudo alinear la cara: la transformación es degenerada.");
        }

        var invA = d / det;
        var invB = -b / det;
        var invC = -c / det;
        var invD = a / det;

        var pixels = new byte[outSize * outSize * 3];
        var sample = new byte[3];
        for (var y = 0; y < outSize; y++)
        {
            for (var x = 0; x < outSize; x++)
            {
                var dx = x - tx;
                var dy = y - ty;
                var sx = invA * dx + invB * dy;
                var sy = invC * dx + invD * dy;
                EngineImage.SampleBilinear(source, sx, sy, sample);
                var offset = (y * outSize + x) * 3;
                pixels[offset] = sample[0];
                pixels[offset + 1] = sample[1];
                pixels[offset + 2] = sample[2];
            }
        }

        return new Bgr24Image(outSize, outSize, pixels) { Source = source.Source };
    }

    /// <summary>
    /// Alineación sin puntos: recorte cuadrado centrado en <paramref name="face"/> redimensionado
    /// a <paramref name="outSize"/>. Se usa cuando el detector no encuentra la cara esperada.
    /// </summary>
    public static Bgr24Image AlignRegion(Bgr24Image source, RawFace face, int outSize)
    {
        var cx = (face.X1 + face.X2) / 2f;
        var cy = (face.Y1 + face.Y2) / 2f;
        var side = Math.Max(1f, Math.Max(face.X2 - face.X1, face.Y2 - face.Y1));
        var x = (int)Math.Round(cx - side / 2f);
        var y = (int)Math.Round(cy - side / 2f);
        var size = Math.Max(1, (int)Math.Round(side));
        var crop = EngineImage.Crop(source, x, y, size, size);
        return EngineImage.Resize(crop, outSize, outSize);
    }

    /// <summary>
    /// Matriz de similitud [a, b, tx, c, d, ty] que lleva los puntos <paramref name="src"/>
    /// a la plantilla escalada a <paramref name="outSize"/>. Sin reflexión.
    /// </summary>
    internal static double[] ComputeTransform(IReadOnlyList<double> src, int outSize = 112)
    {
        if (src.Count < 10)
        {
            throw new ArgumentException("Se esperaban 5 puntos (10 valores).", nameof(src));
        }

        const int n = 5;
        var scaleTemplate = outSize / 112.0;

        double meanSrcX = 0, meanSrcY = 0, meanDstX = 0, meanDstY = 0;
        for (var i = 0; i < n; i++)
        {
            meanSrcX += src[i * 2];
            meanSrcY += src[i * 2 + 1];
            meanDstX += Template[i, 0] * scaleTemplate;
            meanDstY += Template[i, 1] * scaleTemplate;
        }

        meanSrcX /= n;
        meanSrcY /= n;
        meanDstX /= n;
        meanDstY /= n;

        // Similitud en complejos: q = c * p + t. c = Σ(q·conj(p)) / Σ|p|².
        double sumP2 = 0, sumReal = 0, sumImag = 0;
        for (var i = 0; i < n; i++)
        {
            var px = src[i * 2] - meanSrcX;
            var py = src[i * 2 + 1] - meanSrcY;
            var qx = Template[i, 0] * scaleTemplate - meanDstX;
            var qy = Template[i, 1] * scaleTemplate - meanDstY;
            sumP2 += px * px + py * py;
            sumReal += qx * px + qy * py;
            sumImag += qy * px - qx * py;
        }

        if (sumP2 <= 1e-12)
        {
            throw new InvalidOperationException("No se pudo alinear la cara: los puntos de origen son degenerados.");
        }

        var cx = sumReal / sumP2;
        var cy = sumImag / sumP2;
        var tx = meanDstX - (cx * meanSrcX - cy * meanSrcY);
        var ty = meanDstY - (cy * meanSrcX + cx * meanSrcY);

        return [cx, -cy, tx, cy, cx, ty];
    }
}
