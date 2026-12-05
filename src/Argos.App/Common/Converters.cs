using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Argos.App.Shell;

namespace Argos.App.Common;

/// <summary>Convierte un booleano en visibilidad; con <c>Invert=True</c> invierte la condición.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    /// <summary>Si es true, el valor true produce Collapsed.</summary>
    public bool Invert { get; set; }

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is true;
        if (Invert)
            flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility.Visible ^ Invert;
}

/// <summary>Convierte null/empty en Collapsed; con <c>Invert=True</c>, al revés.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    /// <summary>Si es true, un valor no nulo produce Collapsed.</summary>
    public bool Invert { get; set; }

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool hasValue = value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        };
        if (Invert)
            hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Ancho de una columna de `Grid`: `*` cuando el valor tiene contenido y 0 cuando está vacío
/// (para que el nombre de la cabecera ocupe todo el hueco si no hay enlace de carpeta).
/// </summary>
public sealed class NullToStarWidthConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool hasValue = value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        };
        return hasValue ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>La barra superior se oculta en Inicio.</summary>
public sealed class ScreenToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Screen screen && screen != Screen.Home ? Visibility.Visible : Visibility.Collapsed;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Marca una estrella de la fila de filtros (docs/diseno-grafico/tarea-39-filtros.md §4.3): la
/// estrella k sale llena si el valor de estrellas mínimas (o su previsualización) llega a k.
/// </summary>
public sealed class RatingAtLeastConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        int? rating = value switch
        {
            int number => number,
            long number => (int)number,
            _ => null,
        };
        int index = parameter is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : 0;
        return rating is int stars && stars >= index;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Invierte un booleano.</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}

/// <summary>Resta a un número el valor de <c>ConverterParameter</c> (p. ej. alto de pantalla − 48).</summary>
public sealed class SubtractConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double number || parameter is not string text
            || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount))
            throw new NotSupportedException("SubtractConverter espera un número y un ConverterParameter numérico.");

        return Math.Max(0, number - amount);
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Largo de la barra de un año en la columna de la línea temporal (docs/diseno-grafico/
/// tarea-38-linea-temporal.md §5.2): densidad × ancho real de la pista, con un mínimo de
/// <c>Argos.Years.BarMin</c> px. Los dos valores llegan por el `MultiBinding`: la densidad de la
/// fila y el `ActualWidth` de la pista.
/// </summary>
public sealed class DensityToLengthConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2
            || values[0] is not double density || values[1] is not double track)
            return 0d;

        double min = Application.Current?.TryFindResource("Argos.Years.BarMin") is double token ? token : 2;
        if (track <= 0 || density <= 0)
            return min;

        return Math.Max(min, Math.Round(density * track));
    }

    /// <inheritdoc />
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Convierte el nivel de una fila del árbol en su sangría izquierda (docs/DISENO.md §14.2.1):
/// 8 + 16·nivel, con los tokens <c>Argos.Space.8</c> y <c>Argos.Tree.Indent</c> del tema.
/// </summary>
public sealed class LevelToIndentConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        int level = value is int n && n > 0 ? n : 0;
        double left = Token("Argos.Space.8") + Token("Argos.Tree.Indent") * level;
        return new Thickness(left, 0, 0, 0);
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>Lee un token <c>sys:Double</c> del tema; falla si falta, para no duplicar la medida.</summary>
    private static double Token(string key) =>
        Application.Current?.TryFindResource(key) is double value
            ? value
            : throw new InvalidOperationException($"Falta el token de tema {key} para la sangría del árbol.");
}

/// <summary>Convierte un color CSS «#rrggbb» en pincel; un valor vacío o inválido no pinta nada.</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text || string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(text));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
