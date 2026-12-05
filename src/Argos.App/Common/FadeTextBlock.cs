using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Argos.App.Common;

/// <summary>
/// Texto que, cuando no cabe en su hueco, en lugar de puntos suspensivos funde sus últimos
/// <see cref="FadeWidth"/> píxeles a transparente con una máscara de opacidad (tarea 36). Así vale
/// sobre cualquier fondo (reposo, puntero, seleccionado, foco, ambos temas) sin pintar colores. Si el
/// texto cabe, no pone máscara. El ancho natural y el del hueco se comparan en cada pasada de
/// composición, con caché, de modo que sigue al divisor de la columna en tiempo real sin medir de más.
/// </summary>
public sealed class FadeTextBlock : TextBlock
{
    /// <summary>Píxeles que se funden a transparente por la derecha; 0 desactiva el recorte.</summary>
    public static readonly DependencyProperty FadeWidthProperty = DependencyProperty.Register(
        nameof(FadeWidth), typeof(double), typeof(FadeTextBlock),
        new PropertyMetadata(0d, OnFadeWidthChanged));

    private double _slot = double.NaN;
    private double _natural = double.NaN;
    private string? _naturalText;
    private double _naturalFontSize = double.NaN;
    private FontFamily? _naturalFontFamily;
    private double _naturalDpi = double.NaN;

    /// <summary>Crea el bloque y escucha las pasadas de composición para recalcular la máscara.</summary>
    public FadeTextBlock() => LayoutUpdated += OnLayoutUpdated;

    /// <summary>Ancho del degradado de recorte, en píxeles.</summary>
    public double FadeWidth
    {
        get => (double)GetValue(FadeWidthProperty);
        set => SetValue(FadeWidthProperty, value);
    }

    private static void OnFadeWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FadeTextBlock)d).UpdateMask();

    private void OnLayoutUpdated(object? sender, EventArgs e) => UpdateMask();

    /// <summary>Compara el ancho natural del texto con el hueco que le da su columna.</summary>
    private void UpdateMask()
    {
        if (FadeWidth <= 0)
        {
            Clear();
            return;
        }

        double slot = LayoutInformation.GetLayoutSlot(this).Width;
        if (slot <= 0 || double.IsInfinity(slot))
        {
            Clear();
            return;
        }

        double natural = NaturalWidth();
        if (slot == _slot && natural == _natural)
            return;

        _slot = slot;
        _natural = natural;
        OpacityMask = natural > slot ? BuildMask(slot) : null;
    }

    /// <summary>Ancho natural del texto (sin la restricción del hueco), con la tipografía y los
    /// píxeles reales del monitor; se calcula una sola vez y se cachea por texto, tamaño, familia y
    /// ppp. No reescribe el estado de líneas del TextBlock (no mide fuera de una pasada).</summary>
    private double NaturalWidth()
    {
        if (string.IsNullOrEmpty(Text))
            return 0;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_naturalText == Text && _naturalFontSize == FontSize
            && _naturalFontFamily == FontFamily && _naturalDpi == dpi)
            return _natural;

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var formatted = new FormattedText(
            Text,
            CultureInfo.CurrentCulture,
            FlowDirection,
            typeface,
            FontSize,
            Brushes.Black,
            dpi)
        {
            Trimming = TextTrimming.None,
        };

        _naturalText = Text;
        _naturalFontSize = FontSize;
        _naturalFontFamily = FontFamily;
        _naturalDpi = dpi;
        return _natural = formatted.WidthIncludingTrailingWhitespace + Padding.Left + Padding.Right;
    }

    private void Clear()
    {
        _slot = double.NaN;
        OpacityMask = null;
    }

    private Brush BuildMask(double slot)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(Math.Max(0, slot - FadeWidth), 0),
            EndPoint = new Point(slot, 0),
        };
        brush.GradientStops.Add(new GradientStop(Colors.Black, 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        brush.Freeze();
        return brush;
    }
}
