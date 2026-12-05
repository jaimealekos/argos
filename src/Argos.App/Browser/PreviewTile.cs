using System.Windows;
using System.Windows.Media.Imaging;
using Argos.App.Viewer;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>Motivo por el que una celda de la vista previa no muestra la foto.</summary>
public enum PreviewErrorKind
{
    /// <summary>Sin error.</summary>
    None,

    /// <summary>El archivo no está en disco (foto marcada como ausente o fichero borrado).</summary>
    Missing,

    /// <summary>El archivo está, pero no se puede leer.</summary>
    Unreadable,
}

/// <summary>
/// Una foto del mosaico de la vista previa (docs/DISENO.md §8.2.5): su rectángulo en el lienzo, la
/// miniatura instantánea de la caché, la imagen nítida cuando llega y el error si no se puede leer.
/// </summary>
public sealed partial class PreviewTile : ObservableObject
{
    /// <summary>Crea una celda del mosaico para una foto.</summary>
    public PreviewTile(long photoId, string fileName)
    {
        PhotoId = photoId;
        FileName = fileName;
    }

    /// <summary>Identificador de la foto.</summary>
    public long PhotoId { get; }

    /// <summary>Nombre de fichero, para la píldora y la descripción emergente.</summary>
    public string FileName { get; }

    /// <summary>Posición horizontal en el lienzo.</summary>
    [ObservableProperty]
    private double x;

    /// <summary>Posición vertical en el lienzo.</summary>
    [ObservableProperty]
    private double y;

    /// <summary>Ancho de la celda.</summary>
    [ObservableProperty]
    private double width;

    /// <summary>Alto de la celda.</summary>
    [ObservableProperty]
    private double height;

    /// <summary>Miniatura de 512 de la caché, pintada al instante al cambiar la selección.</summary>
    [ObservableProperty]
    private BitmapSource? thumbnail;

    /// <summary>Imagen decodificada a la resolución de la celda, sustituida con fundido.</summary>
    [ObservableProperty]
    private BitmapSource? image;

    /// <summary>La imagen nítida ya ha llegado y debe aparecer con fundido.</summary>
    [ObservableProperty]
    private bool isSharp;

    /// <summary>Motivo por el que no se muestra la foto.</summary>
    [ObservableProperty]
    private PreviewErrorKind errorKind;

    /// <summary>
    /// Rectángulos de cara de esta foto, ya en coordenadas de pantalla. Vacío hasta que la vista
    /// previa los lee en segundo plano (tarea 30); el conmutador los muestra u oculta.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<FaceBoxViewModel> faces = Array.Empty<FaceBoxViewModel>();

    /// <summary>Hay algo que pintar (miniatura o imagen nítida).</summary>
    public bool HasImage => Thumbnail is not null || Image is not null;

    /// <summary>La foto no se puede mostrar (por ausencia o por error de lectura).</summary>
    public bool HasError => ErrorKind != PreviewErrorKind.None;

    /// <summary>Ancho del rectángulo real de la imagen dentro de la celda.</summary>
    public double ImageWidth { get; private set; }

    /// <summary>Alto del rectángulo real de la imagen dentro de la celda.</summary>
    public double ImageHeight { get; private set; }

    /// <summary>Posición horizontal del rectángulo real de la imagen.</summary>
    public double ImageX { get; private set; }

    /// <summary>Posición vertical del rectángulo real de la imagen.</summary>
    public double ImageY { get; private set; }

    /// <summary>Margen que coloca la imagen en su rectángulo real (centrada en la celda).</summary>
    public Thickness ImageMargin => new(ImageX, ImageY, 0, 0);

    /// <summary>Recorte de la imagen con esquinas de radio 4.</summary>
    public Rect ImageClipRect => new(0, 0, ImageWidth, ImageHeight);

    /// <summary>Rectángulo de la imagen dentro de la celda, para que la capa de caras sepa dónde va.</summary>
    public Rect ImageRect => new(ImageX, ImageY, ImageWidth, ImageHeight);

    /// <summary>Margen que ancla la píldora del nombre a la esquina inferior izquierda de la imagen.</summary>
    public Thickness PillMargin =>
        new(ImageX + 6, 0, 0, Math.Max(0, Height - (ImageY + ImageHeight)) + 6);

    /// <summary>Ancho máximo de la píldora, relativo al ancho de la imagen (imagen − 12).</summary>
    public double PillMaxWidth { get; private set; }

    /// <summary>La píldora del nombre se pinta solo si la imagen mide al menos `Argos.Preview.NameMinCell`.</summary>
    public bool ShowNamePill => ImageWidth >= PreviewPanelViewModel.NameMinCell;

    partial void OnWidthChanged(double value) => UpdateImageRect();

    partial void OnHeightChanged(double value) => UpdateImageRect();

    partial void OnThumbnailChanged(BitmapSource? value) => OnImageSourceChanged();

    partial void OnImageChanged(BitmapSource? value) => OnImageSourceChanged();

    partial void OnErrorKindChanged(PreviewErrorKind value) => OnPropertyChanged(nameof(HasError));

    private void OnImageSourceChanged()
    {
        OnPropertyChanged(nameof(HasImage));
        UpdateImageRect();
    }

    /// <summary>
    /// Calcula el rectángulo real con que WPF pinta la foto (`Uniform`): la píldora se ancla a ese rectángulo, no a la celda.
    /// </summary>
    private void UpdateImageRect()
    {
        BitmapSource? source = Image ?? Thumbnail;
        double cellWidth = Math.Max(0, Width);
        double cellHeight = Math.Max(0, Height);

        if (source is null || source.PixelWidth <= 0 || source.PixelHeight <= 0 || cellWidth <= 0 || cellHeight <= 0)
        {
            ImageWidth = 0;
            ImageHeight = 0;
            ImageX = 0;
            ImageY = 0;
            PillMaxWidth = 0;
        }
        else
        {
            // La foto se estira con la celda aunque la imagen cargada tenga menos píxeles: así el
            // arrastre del divisor la escala de forma continua y la decodificación nueva no la hace
            // saltar (tarea 77). Un original pequeño también se amplía: con tope al 100 % la
            // miniatura llenaba la celda y la nítida la encogía al llegar (tarea 121).
            double scale = Math.Min(cellWidth / source.PixelWidth, cellHeight / source.PixelHeight);
            ImageWidth = Math.Round(source.PixelWidth * scale);
            ImageHeight = Math.Round(source.PixelHeight * scale);
            ImageX = Math.Round((cellWidth - ImageWidth) / 2);
            ImageY = Math.Round((cellHeight - ImageHeight) / 2);
            PillMaxWidth = Math.Max(0, ImageWidth - 12);
        }

        OnPropertyChanged(nameof(ImageWidth));
        OnPropertyChanged(nameof(ImageHeight));
        OnPropertyChanged(nameof(ImageX));
        OnPropertyChanged(nameof(ImageY));
        OnPropertyChanged(nameof(ImageMargin));
        OnPropertyChanged(nameof(ImageClipRect));
        OnPropertyChanged(nameof(ImageRect));
        OnPropertyChanged(nameof(PillMargin));
        OnPropertyChanged(nameof(PillMaxWidth));
        OnPropertyChanged(nameof(ShowNamePill));
    }
}
