using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Lomo de año de la rejilla (docs/DISENO.md §14.3 y §15.3): una columna estrecha del alto del hueco
/// de imagen de la celda con las cifras del año apiladas, de arriba abajo. Antes de la primera foto de cada
/// año de la fecha efectiva y antes de la primera foto sin fecha («Sin fecha»).
/// </summary>
public sealed partial class YearSpineCell : GridItem
{
    /// <summary>Marco de la celda por arriba y por abajo: el lomo ocupa el hueco de imagen (§15.3.1).</summary>
    private const double CellFrameInset = 16;

    /// <summary>Texto apilado de las fotos sin fecha: «s.» y «f.» en dos líneas.</summary>
    private const string UndatedStackedText = "s.\nf.";

    /// <summary>
    /// Medidas del lomo por paso (docs/DISENO.md §15.3.2), en el mismo orden que
    /// <see cref="GridSizes.Steps"/>.
    /// </summary>
    private static readonly SpineMetrics[] Table =
    {
        //  Ancho  Cifra  Relleno  Margen  Nervios
        new(28, 12, 5, 4, 0),
        new(32, 14, 8, 4, 1),
        new(36, 16, 10, 5, 2),
        new(40, 18, 12, 5, 2),
        new(44, 21, 14, 6, 2),
        new(48, 24, 14, 6, 2),
    };

    private YearSpineCell(int? year, int photoCount, double cellSize)
    {
        Year = year;
        PhotoCount = photoCount;
        ApplyCellSize(cellSize);
    }

    /// <summary>Crea el lomo de un año, o de las fotos sin fecha si <paramref name="year"/> es null.</summary>
    internal static YearSpineCell Create(int? year, int photoCount, double cellSize) => new(year, photoCount, cellSize);

    /// <summary>Año del lomo, o null si agrupa las fotos sin fecha.</summary>
    public int? Year { get; }

    /// <summary>Número de fotos de esta vista con este año (o sin fecha).</summary>
    public int PhotoCount { get; }

    /// <summary>Texto completo del lomo: «1989» o «Sin fecha» (globo y lector de pantalla).</summary>
    public string YearText => Year is int year ? year.ToString(CultureInfo.InvariantCulture) : "Sin fecha";

    /// <summary>Cifras del año una por línea, o «s.» y «f.» sin fecha (§15.3.3).</summary>
    public string StackedText => Year is int
        ? string.Join('\n', YearText.ToCharArray())
        : UndatedStackedText;

    /// <summary>«Sin fecha»; el lomo se pinta en cursiva (docs/DISENO.md §15.3.3).</summary>
    public bool IsUndated => Year is null;

    /// <summary>Descripción para el lector de pantalla: «Año 1989» / «Fotos sin fecha».</summary>
    public string SpineAutomationName => IsUndated ? "Fotos sin fecha" : $"Año {YearText}";

    /// <summary>«1989 · 412 fotos en esta vista» / «Sin fecha · 57 fotos en esta vista».</summary>
    public string SpineToolTip => $"{YearText} · {PhotoCount} {(PhotoCount == 1 ? "foto" : "fotos")} en esta vista";

    /// <summary>Ancho del lomo; el panel lo usa para el flujo (docs/DISENO.md §14.3.3).</summary>
    [ObservableProperty]
    private double spineWidth;

    /// <summary>Alto del lomo: lado de la celda − 16, el hueco de imagen (§15.3.1).</summary>
    [ObservableProperty]
    private double spineHeight;

    /// <summary>Tamaño de las cifras del lomo (y paso de línea), según el paso.</summary>
    [ObservableProperty]
    private double yearFontSize;

    /// <summary>Ancho del tejuelo (ancho del lomo − 2 × margen lateral).</summary>
    [ObservableProperty]
    private double labelWidth;

    /// <summary>Relleno del tejuelo a lo largo, P de la tabla.</summary>
    [ObservableProperty]
    private Thickness labelPadding;

    /// <summary>Nervios por extremo (0 con S = 96; 1 con S = 128; 2 con S ≥ 160).</summary>
    [ObservableProperty]
    private int ribCount;

    /// <summary>Con S ≥ 160 hay dos nervios por extremo.</summary>
    [ObservableProperty]
    private bool hasTwoRibs;

    /// <summary>Reajusta las medidas al tamaño de miniatura actual (zoom, tarea 3).</summary>
    public void ApplyCellSize(double cellSize)
    {
        SpineMetrics metrics = Table[GridSizes.StepIndex(cellSize)];
        SpineWidth = metrics.Width;
        SpineHeight = cellSize - CellFrameInset;
        LabelWidth = metrics.Width - (2 * metrics.Margin);
        LabelPadding = new Thickness(0, metrics.Padding, 0, metrics.Padding);
        RibCount = metrics.Ribs;
        HasTwoRibs = metrics.Ribs > 1;
        YearFontSize = metrics.FontSize;
    }

    /// <inheritdoc />
    public override double FlowWidth(double cellSize) => SpineWidth;

    /// <summary>Medidas de un paso del deslizador (docs/DISENO.md §15.3.2).</summary>
    private readonly record struct SpineMetrics(double Width, double FontSize, double Padding, double Margin, int Ribs);
}
