using System.Globalization;
using Argos.Core.Analysis;

namespace Argos.App.Common;

/// <summary>
/// Textos compartidos del progreso de un análisis: el panel de análisis y la barra de estado
/// muestran el mismo número y el mismo tiempo restante (tarea 63).
/// </summary>
internal static class AnalysisProgressText
{
    /// <summary>«1.240 de 8.800».</summary>
    public static string Count(AnalysisProgress progress) => $"{Number(progress.Done)} de {Number(progress.Total)}";

    /// <summary>Número con separador de miles español y punto («1.240»).</summary>
    public static string Number(int value) =>
        value.ToString("N0", CultureInfo.InvariantCulture).Replace(',', '.');

    /// <summary>«quedan 25 min», o null si no hay una estimación positiva.</summary>
    public static string? Remaining(TimeSpan? remaining) =>
        remaining is { } left && left > TimeSpan.Zero
            ? $"quedan {Math.Max(1, (int)Math.Round(left.TotalMinutes))} min"
            : null;
}
