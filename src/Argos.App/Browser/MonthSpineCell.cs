using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Lomo de mes de la rejilla (docs/DISENO.md §15.7): una columna más fina que el lomo de año, con
/// «MM.AAAA» apilado y el número de fotos de ese mes. Aparece antes de la primera foto de cada mes
/// dentro de un año, solo con orden por fecha. Las fotos sin fecha o con el mes desconocido (00) no
/// llevan lomo de mes.
/// </summary>
public sealed partial class MonthSpineCell : GridItem
{
    /// <summary>Marco de la celda por arriba y por abajo: el lomo ocupa el hueco de imagen (§15.3.1).</summary>
    private const double CellFrameInset = 16;

    /// <summary>Valores de reserva si aún no hay recursos de tema cargados (pruebas sin Application).</summary>
    private static readonly MonthSpineMetrics[] DefaultTable =
    {
        //  Ancho  Cifra  Relleno  Margen
        new(14, 9, 3, 2),
        new(16, 10, 4, 2),
        new(18, 11, 4, 2),
        new(20, 12, 5, 3),
        new(22, 13, 5, 3),
        new(24, 14, 6, 3),
    };

    private MonthSpineCell(int year, int month, int photoCount, double cellSize)
    {
        Year = year;
        Month = month;
        PhotoCount = photoCount;
        ApplyCellSize(cellSize);
    }

    /// <summary>Crea el lomo de un mes concreto de un año.</summary>
    internal static MonthSpineCell Create(int year, int month, int photoCount, double cellSize) =>
        new(year, month, photoCount, cellSize);

    /// <summary>Año del mes.</summary>
    public int Year { get; }

    /// <summary>Mes (1..12).</summary>
    public int Month { get; }

    /// <summary>Número de fotos de esta vista con este mes y año.</summary>
    public int PhotoCount { get; }

    /// <summary>Texto completo del lomo: «01.2025».</summary>
    public string MonthText =>
        $"{Month.ToString("00", CultureInfo.InvariantCulture)}.{Year.ToString("0000", CultureInfo.InvariantCulture)}";

    /// <summary>Etiqueta una letra por línea, como las cifras del lomo de año (§15.3.3).</summary>
    public string StackedText => string.Join('\n', MonthText.ToCharArray());

    /// <summary>Descripción para el lector de pantalla: «Mes 01.2025».</summary>
    public string MonthAutomationName => $"Mes {MonthText}";

    /// <summary>«01.2025 · 12 fotos en esta vista».</summary>
    public string MonthToolTip => $"{MonthText} · {PhotoCount} {(PhotoCount == 1 ? "foto" : "fotos")} en esta vista";

    /// <summary>Ancho del lomo; el panel lo usa para el flujo.</summary>
    [ObservableProperty]
    private double spineWidth;

    /// <summary>Alto del lomo: lado de la celda − 16, el hueco de imagen (§15.3.1).</summary>
    [ObservableProperty]
    private double spineHeight;

    /// <summary>Tamaño de la etiqueta (y paso de línea), según el paso.</summary>
    [ObservableProperty]
    private double monthFontSize;

    /// <summary>Ancho del tejuelo (ancho del lomo − 2 × margen lateral).</summary>
    [ObservableProperty]
    private double labelWidth;

    /// <summary>Relleno del tejuelo a lo largo.</summary>
    [ObservableProperty]
    private Thickness labelPadding;

    /// <summary>Reajusta las medidas al tamaño de miniatura actual (zoom, tarea 3).</summary>
    public void ApplyCellSize(double cellSize)
    {
        MonthSpineMetrics metrics = MetricsFor(GridSizes.StepIndex(cellSize));
        SpineWidth = metrics.Width;
        SpineHeight = cellSize - CellFrameInset;
        LabelWidth = metrics.Width - (2 * metrics.Margin);
        LabelPadding = new Thickness(0, metrics.Padding, 0, metrics.Padding);
        MonthFontSize = metrics.FontSize;
    }

    /// <inheritdoc />
    public override double FlowWidth(double cellSize) => SpineWidth;

    private static MonthSpineMetrics MetricsFor(int step)
    {
        int size = (int)GridSizes.Steps[step];
        MonthSpineMetrics fallback = DefaultTable[step];
        return new MonthSpineMetrics(
            Resource($"Argos.MonthSpine.W{size}", fallback.Width),
            Resource($"Argos.MonthSpine.Font{size}", fallback.FontSize),
            Resource($"Argos.MonthSpine.Pad{size}", fallback.Padding),
            Resource($"Argos.MonthSpine.Margin{size}", fallback.Margin));
    }

    private static double Resource(string key, double fallback) =>
        Application.Current?.TryFindResource(key) is double value ? value : fallback;

    /// <summary>Medidas de un paso del deslizador (docs/DISENO.md §15.7).</summary>
    private readonly record struct MonthSpineMetrics(double Width, double FontSize, double Padding, double Margin);
}
