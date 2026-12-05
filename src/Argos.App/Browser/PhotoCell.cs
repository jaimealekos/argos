using System.Windows.Media.Imaging;
using Argos.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Una celda de la rejilla: ligera hasta que se ve (la miniatura llega después).
/// Solo lleva el identificador y los atributos que pintan sus insignias.
/// </summary>
public sealed partial class PhotoCell : GridItem
{
    /// <summary>Crea una celda para una foto.</summary>
    public PhotoCell(long photoId, string fileName, string folderRelPath = "")
    {
        PhotoId = photoId;
        FileName = fileName;
        FolderRelPath = folderRelPath;
    }

    /// <summary>Identificador de la foto.</summary>
    public long PhotoId { get; }

    /// <summary>Nombre de fichero, para el pie y las descripciones emergentes.</summary>
    public string FileName { get; }

    /// <summary>Carpeta que la contiene, relativa a la colección; vacía si es la raíz.</summary>
    public string FolderRelPath { get; }

    /// <summary>Miniatura; null mientras no se ha cargado.</summary>
    [ObservableProperty]
    private BitmapSource? thumb;

    /// <summary>Estrellas (0..5).</summary>
    [ObservableProperty]
    private int rating;

    /// <summary>Decisión del usuario.</summary>
    [ObservableProperty]
    private Pick pick;

    /// <summary>Etiqueta de color.</summary>
    [ObservableProperty]
    private ColorLabel color;

    /// <summary>Número de caras detectadas.</summary>
    [ObservableProperty]
    private int faceCount;

    /// <summary>Indica si tiene caras sin nombre.</summary>
    [ObservableProperty]
    private bool hasUnnamedFaces;

    /// <summary>Indica si tiene nota.</summary>
    [ObservableProperty]
    private bool hasNote;

    /// <summary>Indica si tiene grabaciones de voz.</summary>
    [ObservableProperty]
    private bool hasAudio;

    /// <summary>Número de notas de audio de la foto.</summary>
    [ObservableProperty]
    private int audioCount;

    /// <summary>Indica si es la portada de su carpeta.</summary>
    [ObservableProperty]
    private bool isCover;

    /// <summary>Indica si la celda está seleccionada (estado de interfaz).</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>Indica si se está pulsando la celda (estado de interfaz, docs/DISENO.md §8.2.3).</summary>
    [ObservableProperty]
    private bool isPressed;

    /// <summary>Cabecera de grupo por carpeta; solo la lleva la primera celda de cada carpeta.</summary>
    [ObservableProperty]
    private string? groupTitle;

    /// <summary>Segunda línea de la cabecera de grupo: fecha y, si la hay, nota de la carpeta.</summary>
    [ObservableProperty]
    private string? groupSubtitle;

    /// <summary>Es la primera foto de su carpeta: lleva el marbete y el área de imagen más corta.</summary>
    [ObservableProperty]
    private bool isFolderStart;

    /// <summary>Fotos de su carpeta en la vista actual; lo muestra el contador del marbete (§14.3.5).</summary>
    [ObservableProperty]
    private int folderCount;

    /// <summary>Fecha efectiva para el globo de la miniatura; null mientras no se conoce o no hay.</summary>
    [ObservableProperty]
    private string? dateText;

    /// <summary>Estrellas en forma de glifos para la celda («★★★»).</summary>
    public string StarsText => Rating <= 0 ? string.Empty : new string('★', Rating);

    /// <summary>Número de notas si hay más de una; vacío con una sola.</summary>
    public string AudioCountText => AudioCount > 1 ? AudioCount.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    partial void OnRatingChanged(int value) => OnPropertyChanged(nameof(StarsText));

    partial void OnAudioCountChanged(int value) => OnPropertyChanged(nameof(AudioCountText));
}
