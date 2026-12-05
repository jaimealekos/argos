using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Argos.Core.Model;

namespace Argos.App.Common;

/// <summary>
/// Control Escoger (docs/DISENO.md §7.10): alto 48, ancho del contenedor, tres segmentos (icono encima, texto debajo; tarea 156) «✕ Rechazar», «⚑ Pendiente» y
/// «✓ Aceptar». El segmento activo se marca con fondo de selección y su glifo en el color de
/// <see cref="Pick"/>; pulsar el activo deja la foto sin escoger.
/// </summary>
public partial class Segmented : UserControl
{
    private static readonly (Pick Value, string Glyph, string Text)[] Segments =
    {
        (Pick.Rejected, "\uE711", "Rechazar"),
        (Pick.Pending, "\uE7C1", "Pendiente"),
        (Pick.Accepted, "\uE73E", "Aceptar"),
    };

    /// <summary>Decisión actual; <see cref="Pick.None"/> si no hay ninguna.</summary>
    public static readonly DependencyProperty PickProperty = DependencyProperty.Register(
        nameof(Pick), typeof(Pick), typeof(Segmented), new PropertyMetadata(Pick.None, OnVisualChanged));

    /// <summary>Sin edición (modo visor).</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(Segmented), new PropertyMetadata(false, OnVisualChanged));

    private readonly Button[] _buttons = new Button[Segments.Length];
    private readonly TextBlock[] _glyphs = new TextBlock[Segments.Length];
    private readonly TextBlock[] _labels = new TextBlock[Segments.Length];

    /// <summary>Crea el control con sus tres segmentos.</summary>
    public Segmented()
    {
        InitializeComponent();

        for (int index = 0; index < Segments.Length; index++)
        {
            (Pick value, string glyph, string text) = Segments[index];

            var glyphText = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Argos.Font.Icons"),
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
            };
            var labelText = new TextBlock
            {
                Text = text,
                Style = (Style)FindResource("Argos.Text.Caption"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            // Icono encima y texto pequeño debajo: en la columna de datos, estrecha, los tres
            // segmentos con texto al lado no cabían (tarea 156).
            var content = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(2, 0, 2, 0) };
            content.Children.Add(glyphText);
            content.Children.Add(labelText);

            var button = new Button
            {
                Style = (Style)FindResource("Argos.Segment"),
                Tag = value,
                Content = content,
                ToolTip = text,
            };
            AutomationProperties.SetName(button, text);
            button.Click += OnSegmentClick;

            Grid.SetColumn(button, index);
            Root.Children.Add(button);

            _buttons[index] = button;
            _glyphs[index] = glyphText;
            _labels[index] = labelText;
        }

        Refresh();
    }

    /// <summary>Decisión actual.</summary>
    public Pick Pick
    {
        get => (Pick)GetValue(PickProperty);
        set => SetValue(PickProperty, value);
    }

    /// <summary>Sin edición (modo visor).</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>Se dispara con la nueva decisión cuando el usuario la cambia.</summary>
    public event EventHandler<Pick>? PickChanged;

    /// <summary>Nueva decisión al pulsar <paramref name="clicked"/>: repetir la actual deja «sin escoger».</summary>
    public static Pick TogglePick(Pick current, Pick clicked) => current == clicked ? Pick.None : clicked;

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Segmented)d).Refresh();

    private void OnSegmentClick(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly || sender is not Button { Tag: Pick value })
            return;

        PickChanged?.Invoke(this, TogglePick(Pick, value));
    }

    private void Refresh()
    {
        for (int index = 0; index < Segments.Length; index++)
        {
            Pick value = Segments[index].Value;
            bool active = Pick == value && Pick != Pick.None;

            _buttons[index].SetResourceReference(BackgroundProperty,
                active ? "Argos.Brush.SelectionFill" : "Argos.Brush.Card");
            _glyphs[index].SetResourceReference(TextBlock.ForegroundProperty, active
                ? value switch
                {
                    Pick.Rejected => "Argos.Brush.PickRejected",
                    Pick.Pending => "Argos.Brush.PickPending",
                    _ => "Argos.Brush.PickAccepted",
                }
                : "Argos.Brush.TextSecondary");
            _labels[index].SetResourceReference(TextBlock.ForegroundProperty,
                active ? "Argos.Brush.TextPrimary" : "Argos.Brush.TextSecondary");
            _labels[index].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            _buttons[index].IsEnabled = !IsReadOnly;
        }
    }
}
