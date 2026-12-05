using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Argos.App.Common;

/// <summary>
/// Estrellas de valoración (docs/DISENO.md §7.10): cinco zonas de 40×40 con glifo 20. Pasar el
/// puntero por la n-ésima previsualiza n llenas en acento; pulsar la estrella del valor actual
/// quita la valoración.
/// </summary>
public partial class Stars : UserControl
{
    private const int StarCount = 5;
    private const string GlyphFilled = "\uE735";
    private const string GlyphEmpty = "\uE734";

    /// <summary>Valoración de 0 a 5.</summary>
    public static readonly DependencyProperty RatingProperty = DependencyProperty.Register(
        nameof(Rating), typeof(int), typeof(Stars), new PropertyMetadata(0, OnVisualChanged));

    /// <summary>Sin edición (modo visor): se ve la valoración pero no se puede cambiar.</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(Stars), new PropertyMetadata(false, OnVisualChanged));

    private readonly Button[] _buttons = new Button[StarCount];
    private int _preview;

    /// <summary>Crea el control con sus cinco estrellas.</summary>
    public Stars()
    {
        InitializeComponent();

        for (int index = 0; index < StarCount; index++)
        {
            int value = index + 1;
            var button = new Button
            {
                Style = (Style)FindResource("Argos.Button.Icon"),
                Width = 40,
                Height = 40,
                FontSize = 20,
                Tag = value,
                ToolTip = $"{value} estrellas (Ctrl+{value})",
            };
            AutomationProperties.SetName(button, $"{value} estrellas");
            button.Click += OnStarClick;
            button.MouseEnter += (_, _) => { _preview = value; Refresh(); };
            button.MouseLeave += (_, _) => { _preview = 0; Refresh(); };
            _buttons[index] = button;
            Root.Children.Add(button);
        }

        Refresh();
    }

    /// <summary>Valoración actual (0–5).</summary>
    public int Rating
    {
        get => (int)GetValue(RatingProperty);
        set => SetValue(RatingProperty, value);
    }

    /// <summary>Sin edición (modo visor).</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>Se dispara con la nueva valoración cuando el usuario la cambia.</summary>
    public event EventHandler<int>? RatingChanged;

    /// <summary>Nueva valoración al pulsar la estrella <paramref name="clicked"/>: repetir la actual la deja en 0.</summary>
    public static int ToggleRating(int current, int clicked) =>
        clicked == current ? 0 : Math.Clamp(clicked, 0, StarCount);

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((Stars)d).Refresh();

    private void OnStarClick(object sender, RoutedEventArgs e)
    {
        if (IsReadOnly || sender is not Button { Tag: int value })
            return;

        // No se fija aquí: la vista enlaza Rating en un solo sentido y el manejador del evento
        // aplica el cambio; al volver el valor del ViewModel, el control se repinta.
        RatingChanged?.Invoke(this, ToggleRating(Rating, value));
    }

    private void Refresh()
    {
        for (int index = 0; index < StarCount; index++)
        {
            int value = index + 1;
            bool previewing = _preview > 0;
            bool filled = previewing ? value <= _preview : value <= Rating;
            _buttons[index].Content = filled ? GlyphFilled : GlyphEmpty;
            string brush = previewing && filled ? "Argos.Brush.AccentText"
                : value <= Rating ? "Argos.Brush.Star" : "Argos.Brush.StarEmpty";
            _buttons[index].SetResourceReference(ForegroundProperty, brush);
            _buttons[index].IsEnabled = !IsReadOnly;
        }
    }
}
