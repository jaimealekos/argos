using System.Windows;

namespace Argos.App.Browser;

/// <summary>Reparto en filas y columnas del mosaico de la vista previa.</summary>
public readonly record struct MosaicArrangement(int Columns, int Rows)
{
    /// <summary>No hay reparto (sin fotos o sin lienzo).</summary>
    public bool IsEmpty => Columns <= 0 || Rows <= 0;
}

/// <summary>
/// Geometría del mosaico de la vista previa (docs/DISENO.md §8.2.5): se prueban todas las
/// combinaciones de columnas y se puntúa cada una por el tamaño al que quedaría una foto de
/// proporción de referencia (3:2), no por la raíz cuadrada del número.
/// </summary>
public static class MosaicLayout
{
    /// <summary>Separación entre celdas (`Argos.Preview.Gap`).</summary>
    public const double DefaultGap = 4;

    /// <summary>Proporción de referencia para puntuar (`Argos.Preview.ReferenceAspect`).</summary>
    public const double DefaultReferenceAspect = 1.5;

    /// <summary>Tope de fotos del mosaico (`Argos.Preview.MosaicMax`).</summary>
    public const int DefaultMax = 16;

    /// <summary>
    /// Elige el reparto (columnas × filas) que deja cada foto lo mayor posible. Los empates se
    /// resuelven por menos celdas vacías y, después, por más columnas.
    /// </summary>
    public static MosaicArrangement Choose(int count, double width, double height,
        double gap = DefaultGap, double referenceAspect = DefaultReferenceAspect, int max = DefaultMax)
    {
        int visible = Math.Clamp(count, 0, Math.Max(0, max));
        if (visible <= 0 || width <= 0 || height <= 0)
            return default;

        double bestScore = double.NegativeInfinity;
        int bestColumns = 1;
        int bestRows = visible;
        int bestEmpty = int.MaxValue;

        for (int columns = 1; columns <= visible; columns++)
        {
            int rows = (visible + columns - 1) / columns;
            double cellWidth = (width - (columns - 1) * gap) / columns;
            double cellHeight = (height - (rows - 1) * gap) / rows;
            if (cellWidth <= 0 || cellHeight <= 0)
                continue;

            double score = Math.Min(cellWidth, referenceAspect * cellHeight)
                         * Math.Min(cellHeight, cellWidth / referenceAspect);
            int empty = columns * rows - visible;

            bool better = score > bestScore + 1e-9
                || (Math.Abs(score - bestScore) <= 1e-9
                    && (empty < bestEmpty || (empty == bestEmpty && columns > bestColumns)));
            if (!better)
                continue;

            bestScore = score;
            bestColumns = columns;
            bestRows = rows;
            bestEmpty = empty;
        }

        return bestScore == double.NegativeInfinity
            ? default
            : new MosaicArrangement(bestColumns, bestRows);
    }

    /// <summary>Rectángulo de la celda <paramref name="index"/> en un lienzo de tamaño dado.</summary>
    public static Rect CellBounds(MosaicArrangement arrangement, int index,
        double width, double height, double gap = DefaultGap)
    {
        if (arrangement.IsEmpty || index < 0 || index >= arrangement.Columns * arrangement.Rows)
            return Rect.Empty;

        int column = index % arrangement.Columns;
        int row = index / arrangement.Columns;
        double cellWidth = (width - (arrangement.Columns - 1) * gap) / arrangement.Columns;
        double cellHeight = (height - (arrangement.Rows - 1) * gap) / arrangement.Rows;
        return new Rect(column * (cellWidth + gap), row * (cellHeight + gap),
            Math.Max(0, cellWidth), Math.Max(0, cellHeight));
    }
}
