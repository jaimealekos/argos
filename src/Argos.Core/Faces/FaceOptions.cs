namespace Argos.Core.Faces;

/// <summary>Umbrales y parámetros de las sugerencias y la agrupación de caras.</summary>
public sealed record FaceOptions
{
    /// <summary>Similitud coseno mínima para sugerir una persona (ArcFace).</summary>
    public double SuggestThreshold { get; init; } = 0.45;

    /// <summary>Umbral a partir del cual una sugerencia se considera «muy segura».</summary>
    public double HighConfidence { get; init; } = 0.60;

    /// <summary>Número de vecinos confirmados que votan por una persona.</summary>
    public int Neighbors { get; init; } = 7;

    /// <summary>Similitud mínima para que una arista entre en el grafo de agrupación.</summary>
    public double ClusterEdgeThreshold { get; init; } = 0.43;

    /// <summary>Número de vecinos por cara al construir el grafo de agrupación.</summary>
    public int ClusterNeighbors { get; init; } = 20;

    /// <summary>Tamaño mínimo de un grupo; los menores quedan como sueltas.</summary>
    public int MinClusterSize { get; init; } = 2;

    /// <summary>Número máximo de iteraciones de Chinese Whispers.</summary>
    public int Iterations { get; init; } = 20;

    /// <summary>Semilla del orden aleatorio de las iteraciones.</summary>
    public int Seed { get; init; } = 12345;
}
