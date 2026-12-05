using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Timeline;

/// <summary>Tipo de cada fila de la columna de años (docs/diseno-grafico/tarea-38-linea-temporal.md §4).</summary>
public enum TimelineRowKind
{
    /// <summary>Año con fotos: barra y recuento.</summary>
    Year,

    /// <summary>Cabecera de una década con fotos.</summary>
    Decade,

    /// <summary>Año sin fotos dentro de una década con fotos.</summary>
    EmptyYear,

    /// <summary>Tres o más años seguidos sin fotos, plegados en una fila.</summary>
    Gap,

    /// <summary>Década entera sin fotos, en una sola fila.</summary>
    EmptyDecade,

    /// <summary>Fotos sin fecha, fija al pie de la lista.</summary>
    Undated,
}

/// <summary>
/// Una fila de la columna de años: año, cabecera de década, hueco plegado, década vacía o «Sin
/// fecha» (docs/diseno-grafico/tarea-38-linea-temporal.md §4 y §5).
/// </summary>
public sealed partial class TimelineRow : ObservableObject
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Tipo de fila.</summary>
    public required TimelineRowKind Kind { get; init; }

    /// <summary>Año de la fila, si es de tipo <see cref="TimelineRowKind.Year"/>.</summary>
    public int? Year { get; init; }

    /// <summary>Década de la fila, si es de tipo <see cref="TimelineRowKind.Decade"/>.</summary>
    public int? Decade { get; init; }

    /// <summary>Texto del año o de «Sin fecha».</summary>
    public string YearText { get; init; } = string.Empty;

    /// <summary>Texto de la cabecera de década («Años 60») o de la década vacía.</summary>
    public string DecadeText { get; init; } = string.Empty;

    /// <summary>Texto del hueco plegado («1960 – 1967 · sin fotos»).</summary>
    public string GapText { get; init; } = string.Empty;

    /// <summary>Fotos de la fila (0 en años vacíos, huecos y décadas vacías).</summary>
    public int Count { get; init; }

    /// <summary>Densidad relativa al año con más fotos (0..1); el «Sin fecha» no dibuja barra.</summary>
    public double Density { get; init; }

    /// <summary>Lleva 12 px de aire encima (cabeceras de década y décadas vacías salvo la primera).</summary>
    public bool TopGap { get; init; }

    /// <summary>La fila se puede elegir (año, cabecera de década o «Sin fecha»).</summary>
    public bool IsInteractive => Kind is TimelineRowKind.Year or TimelineRowKind.Decade or TimelineRowKind.Undated;

    /// <summary>La fila tiene barra (años y cabeceras de década con fotos; nunca «Sin fecha»).</summary>
    public bool HasBar => Kind is TimelineRowKind.Year && Count > 0;

    /// <summary>Recuento formateado («46», «1.204»), sin la palabra «fotos».</summary>
    public string CountText => Count.ToString("N0", Spanish);

    /// <summary>Nombre para el lector de pantalla.</summary>
    public string AccessibleName => Kind switch
    {
        TimelineRowKind.Year when Count == 1 => $"{YearText}, 1 foto",
        TimelineRowKind.Year => $"{YearText}, {Count} fotos",
        TimelineRowKind.Undated when Count == 1 => "Sin fecha, 1 foto",
        TimelineRowKind.Undated => $"Sin fecha, {Count} fotos",
        TimelineRowKind.Decade => $"{DecadeText}, {Count} fotos",
        TimelineRowKind.EmptyDecade => $"{DecadeText} · sin fotos",
        TimelineRowKind.Gap => GapText,
        _ => YearText,
    };

    /// <summary>La fila está elegida (placa e indicador de acento).</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>La fila es un año de la década elegida (sus barras van en acento).</summary>
    [ObservableProperty]
    private bool isInSelectedDecade;
}
