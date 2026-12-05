using System.Globalization;
using System.Windows.Media.Imaging;

namespace Argos.App.Home;

/// <summary>Tarjeta de una colección en Inicio: mosaico de portadas, nombre, número de fotos y ruta.</summary>
public sealed record CollectionCard(
    string Path,
    string Name,
    int? PhotoCount,
    IReadOnlyList<BitmapSource> Covers,
    bool Available,
    string? LastOpenedText,
    BitmapSource? CustomCover = null,
    bool ReadOnly = false)
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>«15.234 fotos» o «1 foto», vacío si aún no se ha contado.</summary>
    public string PhotosText => PhotoCount is int count
        ? count == 1 ? "1 foto" : $"{count.ToString("N0", Spanish)} fotos"
        : string.Empty;

    /// <summary>Indica si la colección tiene una foto de portada propia.</summary>
    public bool HasCustomCover => CustomCover is not null;

    /// <summary>Indica si hay algo que enseñar en la zona de portada.</summary>
    public bool HasCovers => HasCustomCover || Covers.Count > 0;
}
