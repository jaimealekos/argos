using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Argos.App.Faces;

/// <summary>
/// Color de la barra de parecido de una tarjeta de cara: verde a partir del 90 %, acento entre el
/// 70 % y el 89 % y gris por debajo (docs/diseno-grafico/tarea-64-caras.md §6.2).
/// </summary>
public sealed class ScoreBrushConverter : IValueConverter
{
    /// <summary>Parecido a partir del cual la barra es verde de éxito.</summary>
    private const double SuccessThreshold = 0.9;

    /// <summary>Parecido a partir del cual la barra usa el color de acento.</summary>
    private const double AccentThreshold = 0.7;

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double score = value is double number ? number : 0;
        return Application.Current?.TryFindResource(BrushKey(score)) as Brush ?? Brushes.Gray;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>Clave del pincel del relleno para un parecido entre 0 y 1.</summary>
    internal static string BrushKey(double score) => score >= SuccessThreshold
        ? "Argos.Brush.Success"
        : score >= AccentThreshold
            ? "Argos.Brush.Accent"
            : "Argos.Brush.TextTertiary";
}
