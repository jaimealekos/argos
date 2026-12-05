namespace Argos.App.Browser;

/// <summary>
/// Paradas del deslizador de tamaño de miniatura (docs/DISENO.md §8.2.3) y su índice de paso, que
/// ordena las tablas de medidas del lomo y del marbete (§14.3.3).
/// </summary>
internal static class GridSizes
{
    /// <summary>Lados de miniatura del deslizador, en orden.</summary>
    internal static readonly double[] Steps = { 96, 128, 160, 200, 256, 320 };

    /// <summary>Parada igual o menor que el lado de la celda (la última, si lo supera).</summary>
    internal static int StepIndex(double cellSize)
    {
        int index = 0;
        for (int step = 0; step < Steps.Length; step++)
        {
            if (cellSize >= Steps[step])
                index = step;
        }

        return index;
    }
}
