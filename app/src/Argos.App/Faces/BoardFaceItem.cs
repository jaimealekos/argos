using System.Globalization;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Faces;

/// <summary>
/// Cara mostrada en la mesa de agrupación: su recorte, si está seleccionada, si lleva el cursor
/// de teclado y el parecido con la persona o el resto del grupo («87 %»), cuando lo tiene.
/// </summary>
public sealed partial class BoardFaceItem : ObservableObject
{
    /// <summary>Crea la tarjeta de una cara de la mesa.</summary>
    public BoardFaceItem(long faceId, long photoId, double? score, string? scoreSubject = null)
    {
        FaceId = faceId;
        PhotoId = photoId;
        Score = score;
        ScoreSubject = scoreSubject;
    }

    /// <summary>Identificador de la cara.</summary>
    public long FaceId { get; }

    /// <summary>Identificador de la foto a la que pertenece.</summary>
    public long PhotoId { get; }

    /// <summary>Parecido entre 0 y 1, o null si no hay cifra (Caras sueltas).</summary>
    public double? Score { get; }

    /// <summary>Con qué se compara el parecido: la persona sugerida o el resto del grupo.</summary>
    public string? ScoreSubject { get; }

    /// <summary>Porcentaje del parecido («87 %»), o null.</summary>
    public string? ScoreText => Score is double value
        ? (value * 100).ToString("0", CultureInfo.InvariantCulture) + '\u00A0' + "%"
        : null;

    /// <summary>«87 % de parecido con Carlos Lema», o null si no hay cifra.</summary>
    public string? ScoreTooltip => ScoreText is { } text && ScoreSubject is { } subject
        ? $"{text} de parecido con {subject}"
        : null;

    /// <summary>Recorte cuadrado de la cara.</summary>
    [ObservableProperty]
    private BitmapSource? crop;

    /// <summary>La cara está seleccionada en la mesa.</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>La cara lleva el cursor de teclado (anillo de foco de la tarjeta).</summary>
    [ObservableProperty]
    private bool isCursor;

    /// <summary>Ya se pidió cargar su recorte (lo carga la mesa solo para el rango visible).</summary>
    internal bool CropRequested { get; set; }
}
