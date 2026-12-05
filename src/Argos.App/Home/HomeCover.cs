using System.Windows;
using Argos.Core.Model;

namespace Argos.App.Home;

/// <summary>
/// Medidas y filtro de la foto de portada. La proporción sale de los recursos con nombre
/// <c>Argos.Home.CoverWidth</c>/<c>Argos.Home.CoverHeight</c> de Theme/Metrics.xaml, compartidos con la
/// tarjeta de Inicio; sin aplicación (pruebas) se carga ese mismo diccionario, sin duplicar valores.
/// </summary>
internal static class HomeCover
{
    private static readonly Lazy<ResourceDictionary?> Metrics = new(LoadMetrics);

    /// <summary>El recorte se guarda al doble del tamaño de la zona de portada.</summary>
    public const int OutputScale = 2;

    /// <summary>
    /// Fracción máxima del ancho y del alto del área de trabajo que ocupa el marco del diálogo de
    /// encuadre.
    /// </summary>
    public const double EditorWorkAreaFraction = 0.6;

    /// <summary>Tamaño de la zona de portada, en unidades de pantalla.</summary>
    public static (double Width, double Height) FrameSize() =>
        (ReadResource("Argos.Home.CoverWidth"), ReadResource("Argos.Home.CoverHeight"));

    /// <summary>
    /// Proporción del retrato de Personas (Argos.Width.Portrait / Argos.Height.Portrait, 144×192),
    /// compartida por la tarjeta y el diálogo de encuadre.
    /// </summary>
    public static double PortraitAspect() =>
        ReadResource("Argos.Width.Portrait") / ReadResource("Argos.Height.Portrait");

    /// <summary>
    /// Marco del diálogo de encuadre para una proporción y un área de trabajo. Conserva la proporción
    /// <paramref name="aspect"/> y ocupa como mucho <see cref="EditorWorkAreaFraction"/> del ancho y del
    /// alto de la pantalla, sin bajar del tamaño mínimo de la tarjeta de Inicio; así el recorte se ve
    /// grande pero nunca empeora en pantallas diminutas. El área es la del monitor principal
    /// (<c>SystemParameters.WorkArea</c>).
    /// </summary>
    public static Size EditorFrameSize(double aspect, Size workArea, Size minSize)
    {
        if (!(aspect > 0) || !double.IsFinite(aspect))
            return minSize;

        double width = Math.Min(
            workArea.Width * EditorWorkAreaFraction,
            workArea.Height * EditorWorkAreaFraction * aspect);
        width = Math.Max(width, Math.Max(minSize.Width, minSize.Height * aspect));
        return new Size(width, width / aspect);
    }

    /// <summary>Filtro del selector con las extensiones que Argos sabe leer.</summary>
    public static string ImageFilter
    {
        get
        {
            string patterns = string.Join(';', MediaFormats.ImageExtensions
                .Concat(MediaFormats.RawExtensions)
                .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase)
                .Select(extension => "*" + extension));
            return $"Imágenes|{patterns}|Todos los archivos|*.*";
        }
    }

    private static double ReadResource(string key)
    {
        object? value = Application.Current?.TryFindResource(key);
        value ??= Metrics.Value?[key];
        return value is double number && number > 0 && double.IsFinite(number)
            ? number
            : throw new InvalidOperationException(
                $"Falta el recurso '{key}' en Theme/Metrics.xaml; la tarjeta de Inicio no puede medir su portada.");
    }

    private static ResourceDictionary? LoadMetrics()
    {
        try
        {
            return new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Argos;component/Theme/Metrics.xaml", UriKind.Absolute),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"No puedo cargar Theme/Metrics.xaml: {ex.Message}");
            return null;
        }
    }
}
