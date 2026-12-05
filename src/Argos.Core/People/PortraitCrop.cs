using Argos.Core.Collections;
using Argos.Core.Model;

namespace Argos.Core.People;

/// <summary>
/// Encuadre del retrato de una persona (docs/DISENO.md §8.4): marco fijo con la proporción de la
/// tarjeta de Personas (3:4) y rectángulo normalizado sobre la foto ya orientada. Comparte la
/// geometría de la portada de colección (<see cref="CoverViewport"/>) para no duplicarla.
/// </summary>
public static class PortraitCrop
{
    /// <summary>
    /// Margen del cuadrado que recorta el motor alrededor de la cara
    /// (<c>EngineImage.CropFaceJpeg</c>): lado = 1,4 × mayor de ancho y alto.
    /// </summary>
    public const double FaceSquareMargin = 1.4;

    /// <summary>
    /// Encuadre inicial a partir del rectángulo de la cara, con la proporción del retrato. Parte
    /// del cuadrado que ya se veía (1,4 × el lado mayor de la cara, centrado) y lo amplía a la
    /// proporción del retrato, centrado en la cara y recortado a la foto.
    /// </summary>
    /// <param name="face">Rectángulo de la cara en coordenadas normalizadas de la foto orientada.</param>
    /// <param name="photoWidth">Ancho de la foto ya orientada, en píxeles.</param>
    /// <param name="photoHeight">Alto de la foto ya orientada, en píxeles.</param>
    /// <param name="aspect">Proporción del marco (ancho / alto), por ejemplo 144/192 = 0,75.</param>
    public static CoverCrop FromFace(NormRect face, double photoWidth, double photoHeight, double aspect)
    {
        if (!(photoWidth > 0) || !double.IsFinite(photoWidth))
            throw new ArgumentOutOfRangeException(nameof(photoWidth), "El ancho de la foto debe ser positivo.");
        if (!(photoHeight > 0) || !double.IsFinite(photoHeight))
            throw new ArgumentOutOfRangeException(nameof(photoHeight), "El alto de la foto debe ser positivo.");
        if (!(aspect > 0) || !double.IsFinite(aspect))
            throw new ArgumentOutOfRangeException(nameof(aspect), "La proporción del retrato debe ser positiva.");

        NormRect clamped = face.Clamp();
        double faceWidth = clamped.W * photoWidth;
        double faceHeight = clamped.H * photoHeight;
        double centerX = (clamped.X + clamped.W / 2) * photoWidth;
        double centerY = (clamped.Y + clamped.H / 2) * photoHeight;

        double cropWidth;
        double cropHeight;
        if (faceWidth <= 0 || faceHeight <= 0)
        {
            (cropWidth, cropHeight) = LargestInside(photoWidth, photoHeight, aspect);
            centerX = photoWidth / 2;
            centerY = photoHeight / 2;
        }
        else
        {
            // Lo que se veía era el cuadrado del motor mostrado con Uniform: se conserva su
            // anchura y se amplía en vertical hasta la proporción del retrato.
            cropWidth = Math.Max(1.0, FaceSquareMargin * Math.Max(faceWidth, faceHeight));
            cropHeight = cropWidth / aspect;
        }

        if (cropWidth > photoWidth || cropHeight > photoHeight)
            (cropWidth, cropHeight) = LargestInside(photoWidth, photoHeight, aspect);

        double x = Math.Clamp(centerX - cropWidth / 2, 0, Math.Max(0, photoWidth - cropWidth));
        double y = Math.Clamp(centerY - cropHeight / 2, 0, Math.Max(0, photoHeight - cropHeight));
        return new CoverCrop(x / photoWidth, y / photoHeight, cropWidth / photoWidth, cropHeight / photoHeight);
    }

    /// <summary>
    /// Verdadero si el rectángulo tiene la proporción pedida dentro de la tolerancia del 1 % que
    /// usa la portada de colección para el redondeo de píxeles.
    /// </summary>
    public static bool MatchesAspect(CoverCrop crop, double photoWidth, double photoHeight, double aspect)
    {
        if (!crop.IsValid || !(photoWidth > 0) || !(photoHeight > 0) || !(aspect > 0))
            return false;

        double cropAspect = crop.Width * photoWidth / (crop.Height * photoHeight);
        return Math.Abs(cropAspect / aspect - 1) <= CollectionCover.CropAspectTolerance;
    }

    private static (double Width, double Height) LargestInside(double photoWidth, double photoHeight, double aspect)
    {
        if (photoWidth / photoHeight > aspect)
            return (photoHeight * aspect, photoHeight);

        return (photoWidth, photoWidth / aspect);
    }
}
