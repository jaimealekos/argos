using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Argos.App.Printing;

/// <summary>Recursos de Argos para las ventanas de impresión construidas en código.</summary>
internal static class PrintTheme
{
    /// <summary>Pincel del tema activo; si falta la clave, el color de reserva.</summary>
    public static Brush Brush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    /// <summary>Estilo del tema activo, o null para dejar el implícito.</summary>
    public static Style? Style(string key) => Application.Current?.TryFindResource(key) as Style;

    /// <summary>Familia tipográfica de Argos.</summary>
    public static FontFamily Font =>
        Application.Current?.TryFindResource("Argos.Font.Text") as FontFamily ?? new FontFamily("Segoe UI");

    /// <summary>Aplica fondo, texto y tipografía de Argos a una ventana.</summary>
    public static void Apply(Window window)
    {
        window.Background = Brush("Argos.Brush.Window", Brushes.White);
        window.Foreground = Brush("Argos.Brush.TextPrimary", Brushes.Black);
        window.FontFamily = Font;
    }

    /// <summary>Texto con un estilo de Argos y el pincel indicado.</summary>
    public static TextBlock Label(string text, string brushKey = "Argos.Brush.TextPrimary",
        string styleKey = "Argos.Text.Body")
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        if (Style(styleKey) is { } style)
            block.Style = style;
        block.Foreground = Brush(brushKey, Brushes.Black);
        return block;
    }

    /// <summary>Aplica a un botón el estilo de Argos indicado.</summary>
    public static T Styled<T>(T button, string styleKey) where T : Button
    {
        if (Style(styleKey) is { } style)
            button.Style = style;
        return button;
    }
}
