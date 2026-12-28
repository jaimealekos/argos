namespace Argos.Core.Analysis;

/// <summary>Tareas de análisis que se pueden pedir en una ejecución.</summary>
[Flags]
public enum AnalysisTasks
{
    None = 0,

    /// <summary>Detección, huella y recorte de caras.</summary>
    Faces = 1,

    /// <summary>Huella imagen-texto del contenido.</summary>
    Content = 2,
}

/// <summary>Umbrales y ajustes del análisis por lotes; todos los valores por defecto están documentados.</summary>
public sealed record AnalysisOptions
{
    /// <summary>Lado mínimo de una cara, en píxeles de la foto original.</summary>
    public int MinFacePx { get; init; } = 36;

    /// <summary>Puntuación mínima del detector para conservar una cara.</summary>
    public double MinDetScore { get; init; } = 0.6;

    /// <summary>
    /// Nitidez mínima del recorte (varianza del laplaciano del 60 % central en gris).
    /// Por debajo, la cara se considera borrosa y no se propone.
    /// </summary>
    public double MinSharpness { get; init; } = 40;

    /// <summary>IoU a partir del cual una detección se asocia a una cara ya existente en la foto.</summary>
    public double MatchExistingIoU { get; init; } = 0.4;

    /// <summary>Número máximo de peticiones simultáneas al motor.</summary>
    public int Parallelism { get; init; } = 4;

    /// <summary>Ignora lo ya analizado y vuelve a procesar todas las fotos.</summary>
    public bool Reprocess { get; init; }
}
