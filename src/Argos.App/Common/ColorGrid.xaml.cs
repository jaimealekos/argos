using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Argos.Core.Model;

namespace Argos.App.Common;

/// <summary>
/// Rejilla de etiqueta de color (docs/DISENO.md §7.10): 5×2 celdas de 44×40 con círculo 24. La
/// seleccionada lleva aro de 2 px del color de texto y una marca ✓; con el puntero encima, aro de
/// 1 px. Pulsar la que ya está deja la foto sin color.
/// </summary>
public partial class ColorGrid : UserControl
{
    private static readonly ColorLabel[] Order =
    {
        ColorLabel.None, ColorLabel.Red, ColorLabel.Orange, ColorLabel.Yellow, ColorLabel.Green,
        ColorLabel.Blue, ColorLabel.Magenta, ColorLabel.Gray, ColorLabel.Black, ColorLabel.White,
    };

    private static readonly string[] Names =
    {
        "Sin color", "Rojo", "Naranja", "Amarillo", "Verde", "Azul", "Magenta", "Gris", "Negro", "Blanco",
    };

    /// <summary>Color actual; <see cref="ColorLabel.None"/> si no tiene.</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(ColorLabel), typeof(ColorGrid), new PropertyMetadata(ColorLabel.None, OnVisualChanged));

    /// <summary>Sin edición (modo visor).</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(ColorGrid), new PropertyMetadata(false, OnVisualChanged));

    private readonly Button[] _buttons = new Button[Order.Length];
    private readonly Ellipse[] _rings = new Ellipse[Order.Length];
    private readonly TextBlock[] _checks = new TextBlock[Order.Length];
    private ColorLabel? _hover;

    /// <summary>Crea el control con sus diez colores.</summary>
    public ColorGrid()
    {
        InitializeComponent();

        for (int index = 0; index < Order.Length; index++)
        {
            ColorLabel color = Order[index];
            Ellipse ring = BuildRing();
            TextBlock check = BuildCheck(color);

            var content = new Grid { Width = 30, Height = 30 };
            content.Children.Add(BuildDisc(color));
            content.Children.Add(ring);
            content.Children.Add(check);

            var button = new Button
            {
                Style = (Style)FindResource("Argos.ColorCell"),
                Tag = color,
                Content = content,
                ToolTip = color == ColorLabel.None ? "Sin color" : $"{Names[index]} (Ctrl+Alt+{index})",
            };
            AutomationProperties.SetName(button, color == ColorLabel.None ? "Sin color" : Names[index]);
            button.Click += OnColorClick;
            button.MouseEnter += (_, _) => { _hover = color; Refresh(); };
            button.MouseLeave += (_, _) => { _hover = null; Refresh(); };
            Root.Children.Add(button);

            _buttons[index] = button;
            _rings[index] = ring;
            _checks[index] = check;
        }

        Refresh();
    }

    /// <summary>Color actual.</summary>
    public ColorLabel Value
    {
        get => (ColorLabel)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>Sin edición (modo visor).</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>Se dispara con el nuevo color cuando el usuario lo cambia.</summary>
    public event EventHandler<ColorLabel>? ValueChanged;

    /// <summary>Nuevo color al pulsar <paramref name="clicked"/>: repetir el actual deja «sin color».</summary>
    public static ColorLabel ToggleColor(ColorLabel current, ColorLabel clicked) =>
        current == clicked ? ColorLabel.None : clicked;

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ColorGrid)d).Refresh();

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly || sender is not Button { Tag: ColorLabel color })
            return;

        ValueChanged?.Invoke(this, ToggleColor(Value, color));
    }

    private Ellipse BuildDisc(ColorLabel color)
    {
        var disc = new Ellipse
        {
            Width = 24,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (color == ColorLabel.None)
        {
            disc.SetResourceReference(Shape.StrokeProperty, "Argos.Brush.StrokeField");
            disc.StrokeThickness = 1.5;
        }
        else
        {
            disc.SetResourceReference(Shape.FillProperty, "Argos.Brush.Label." + color);
        }

        return disc;
    }

    private static Ellipse BuildRing() => new()
    {
        Width = 30,
        Height = 30,
        StrokeThickness = 1,
        Stroke = Brushes.Transparent,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock BuildCheck(ColorLabel color) => new()
    {
        Text = "\uE73E",
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
        Foreground = color is ColorLabel.Yellow or ColorLabel.White
            ? new SolidColorBrush(Color.FromRgb(0x1C, 0x1B, 0x19))
            : Brushes.White,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
    };

    private void Refresh()
    {
        for (int index = 0; index < Order.Length; index++)
        {
            ColorLabel color = Order[index];
            bool selected = Value == color;

            _rings[index].StrokeThickness = selected ? 2 : 1;
            _rings[index].SetResourceReference(Shape.StrokeProperty, selected
                ? "Argos.Brush.TextPrimary"
                : _hover == color ? "Argos.Brush.StrokeField" : "Argos.Brush.Label.None");
            _checks[index].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _buttons[index].IsEnabled = !IsReadOnly;
        }
    }
}
