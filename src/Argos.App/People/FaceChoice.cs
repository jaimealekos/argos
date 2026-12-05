using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.People;

/// <summary>
/// Cara candidata a retrato en el selector «Cambiar retrato» (docs/DISENO.md §8.4): su recorte,
/// si es el retrato actual, su año y si todavía está sin confirmar. El recorte se carga en segundo
/// plano, así que la miniatura primero se pinta con el hueco vacío del mismo tamaño.
/// </summary>
public partial class FaceChoice : ObservableObject
{
    /// <summary>Crea la candidata con su descripción emergente y su nombre accesible.</summary>
    public FaceChoice(long faceId, bool isCurrent, string toolTip, string accessibleName,
        string? yearText = null, bool isUnconfirmed = false)
    {
        FaceId = faceId;
        IsCurrent = isCurrent;
        ToolTip = toolTip;
        IsUnconfirmed = isUnconfirmed;
        YearText = yearText;
        Caption = (yearText, isUnconfirmed) switch
        {
            (null, true) => "Sin confirmar",
            (string year, true) => $"{year} · sin confirmar",
            _ => yearText,
        };
        string name = isUnconfirmed ? $"{accessibleName}, sin confirmar" : accessibleName;
        AccessibleName = isCurrent ? $"{name}, retrato actual" : name;
    }

    /// <summary>Cara de `faces.db` que aporta el recorte.</summary>
    public long FaceId { get; }

    /// <summary>Recorte 3:4 ya decodificado, o null mientras se carga.</summary>
    [ObservableProperty]
    private BitmapSource? crop;

    /// <summary>Es el retrato actual de la persona.</summary>
    public bool IsCurrent { get; }

    /// <summary>La cara está sugerida por Argos y todavía no se ha confirmado.</summary>
    public bool IsUnconfirmed { get; }

    /// <summary>Año de la foto, o null si no se conoce.</summary>
    public string? YearText { get; }

    /// <summary>Línea bajo el recorte: el año, «Sin confirmar» o ambos, o null.</summary>
    public string? Caption { get; }

    /// <summary>Hay algo que mostrar bajo el recorte.</summary>
    public bool HasCaption => Caption is not null;

    /// <summary>Nombre accesible de la miniatura, «Cara de IMG_0012.jpg, agosto de 1989».</summary>
    public string AccessibleName { get; }

    /// <summary>Descripción emergente de la cara, «IMG_0012.jpg · agosto de 1989».</summary>
    public string ToolTip { get; }
}
