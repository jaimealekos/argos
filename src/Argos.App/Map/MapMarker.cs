using System.Globalization;
using System.Windows;
using System.Windows.Media.Imaging;
using Argos.Core.Geo;

namespace Argos.App.Map;

/// <summary>
/// Marcador del mapa: un grupo de fotos o una foto suelta (docs/diseno-grafico/tarea-68-mapa.md
/// §5). El control lo pinta con <see cref="System.Windows.Media.DrawingContext"/>; esta clase
/// guarda su posición en pantalla, su estado y la miniatura ya decodificada.
/// </summary>
public sealed class MapMarker
{
    /// <summary>Caja del marcador en píxeles lógicos (marco de papel incluido).</summary>
    public const double Size = 64;

    /// <summary>Crea el marcador de un grupo.</summary>
    public MapMarker(GeoCluster cluster, Point screen)
    {
        Cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
        Screen = screen;
    }

    /// <summary>Grupo que representa.</summary>
    public GeoCluster Cluster { get; }

    /// <summary>Centro del marcador en coordenadas de pantalla.</summary>
    public Point Screen { get; set; }

    /// <summary>Miniatura de la foto representativa, o null mientras llega.</summary>
    public BitmapSource? Photo { get; set; }

    /// <summary>No se ha podido leer la miniatura: el hueco lleva el glifo de imagen rota.</summary>
    public bool PhotoFailed { get; set; }

    /// <summary>El puntero está encima; el control lo escala en código.</summary>
    public bool IsHovered { get; set; }

    /// <summary>Sus fotos son las que enseña la rejilla.</summary>
    public bool IsSelected { get; set; }

    /// <summary>Tiene el foco de teclado en el modo marcadores.</summary>
    public bool IsFocused { get; set; }

    /// <summary>Opacidad interpolada al nacer o fundirse.</summary>
    public double Opacity { get; set; } = 1;

    /// <summary>Escala del puntero encima (1 en reposo, 1,06 con el puntero).</summary>
    public double Scale { get; set; } = 1;

    /// <summary>
    /// Entra con fundido al llegar su miniatura: solo los marcadores de un nivel nuevo de grupos.
    /// Los que aparecen al desplazarse al mismo nivel nacen opacos.
    /// </summary>
    public bool EnteringWithFade { get; set; }

    /// <summary>
    /// Momento en que empezó el fundido de entrada; <see cref="DateTime.MinValue"/> = sin fundido.
    /// Se fija al llegar la miniatura o al fallar su carga.
    /// </summary>
    public DateTime BornAt { get; set; } = DateTime.MinValue;

    /// <summary>Fotos del grupo.</summary>
    public int Count => Cluster.Count;

    /// <summary>Es una sola foto, sin insignia.</summary>
    public bool IsSinglePhoto => Cluster.Count <= 1;

    /// <summary>La caja de acierto incluye la insignia, que sobresale por arriba y por la derecha.</summary>
    public Rect HitBox
    {
        get
        {
            double extra = IsSinglePhoto ? 0 : 8;
            return new Rect(Screen.X - Size / 2, Screen.Y - Size / 2 - extra / 2,
                Size + extra, Size + extra / 2);
        }
    }

    /// <summary>«1.204», «12.345» o «123 mil», con punto de millares (tarea-68 §5.1).</summary>
    public string CountText => FormatCount(Count);

    /// <summary>Formato del recuento de la insignia.</summary>
    public static string FormatCount(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "El recuento no puede ser negativo.");
        if (count >= 100_000)
            return $"{count / 1000} mil";
        return count.ToString("N0", CultureInfo.GetCultureInfo("es-ES")).Replace('\u00A0', '.');
    }
}
