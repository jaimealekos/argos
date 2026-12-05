using System;

namespace Argos.Core.People;

/// <summary>
/// Puntuación de calidad de un retrato para elegir la cara de portada (docs/DISENO.md §8.4).
/// Función pura: cuanto mayor sea el valor, mejor retrato. Combina el tamaño de la cara en
/// píxeles del original, la confianza del detector y una proporción razonable del rectángulo.
/// Las caras demasiado pequeñas (lado menor por debajo del umbral) quedan siempre al final.
/// No mide nitidez: haría falta la imagen y queda fuera de este encargo.
/// </summary>
public static class PortraitScore
{
    /// <summary>Lado menor de la cara, en píxeles del original, por debajo del cual va al final.</summary>
    public const int DefaultMinimumSidePixels = 80;

    /// <summary>Lado de cara, en píxeles, que alcanza la puntuación máxima de tamaño.</summary>
    public const int ReferenceSidePixels = 320;

    /// <summary>Peso del tamaño de la cara en la puntuación final.</summary>
    private const double SizeWeight = 0.5;

    /// <summary>Peso de la confianza del detector en la puntuación final.</summary>
    private const double DetectionWeight = 0.3;

    /// <summary>Peso de la proporción del rectángulo en la puntuación final.</summary>
    private const double ProportionWeight = 0.2;

    /// <summary>Confianza que se supone cuando la cara no trae puntuación del detector.</summary>
    private const double NeutralDetectionScore = 0.5;

    /// <summary>Corrección que se resta a las caras pequeñas para que ordenen por detrás de todas.</summary>
    private const double TooSmallPenalty = 10.0;

    /// <summary>
    /// Puntuación de una cara sin tamaño válido (rectángulo vacío o foto sin dimensiones): queda
    /// por debajo incluso de las caras pequeñas penalizadas.
    /// </summary>
    public const double InvalidScore = -(TooSmallPenalty + 1.0);

    /// <summary>
    /// Puntuación de un retrato. Devuelve <see cref="InvalidScore"/> si el tamaño no es positivo;
    /// resta una corrección grande a las caras con lado menor por debajo de
    /// <paramref name="minimumSidePixels"/>.
    /// </summary>
    /// <param name="faceWidthPixels">Ancho del rectángulo de la cara en píxeles del original.</param>
    /// <param name="faceHeightPixels">Alto del rectángulo de la cara en píxeles del original.</param>
    /// <param name="detectionScore">Confianza del detector [0,1], o null si no la hay.</param>
    /// <param name="minimumSidePixels">Umbral del lado menor; por defecto 80 px.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="minimumSidePixels"/> no es positivo.</exception>
    public static double Compute(int faceWidthPixels, int faceHeightPixels, double? detectionScore,
        int minimumSidePixels = DefaultMinimumSidePixels)
    {
        if (minimumSidePixels <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumSidePixels), minimumSidePixels,
                "El umbral de tamaño de la cara debe ser mayor que cero.");

        if (faceWidthPixels <= 0 || faceHeightPixels <= 0)
            return InvalidScore;

        int side = Math.Min(faceWidthPixels, faceHeightPixels);
        double size = Math.Clamp(side / (double)ReferenceSidePixels, 0, 1);
        double detection = Math.Clamp(detectionScore ?? NeutralDetectionScore, 0, 1);
        double ratio = faceWidthPixels / (double)faceHeightPixels;
        double proportion = 1.0 / (1.0 + Math.Abs(Math.Log(ratio)));

        double score = SizeWeight * size + DetectionWeight * detection + ProportionWeight * proportion;
        if (side < minimumSidePixels)
            score -= TooSmallPenalty;

        return score;
    }
}
