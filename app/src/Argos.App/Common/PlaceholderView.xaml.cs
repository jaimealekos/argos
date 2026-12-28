using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Common;

/// <summary>Vista provisional para las pantallas que aún no implementa su módulo `app-*`.</summary>
public partial class PlaceholderView : UserControl
{
    /// <summary>Título de la pantalla.</summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PlaceholderView), new PropertyMetadata(string.Empty));

    /// <summary>Texto explicativo del estado vacío.</summary>
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(PlaceholderView), new PropertyMetadata(string.Empty));

    /// <summary>Glifo Segoe Fluent que ilustra el estado.</summary>
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(PlaceholderView), new PropertyMetadata("\uE8B9"));

    /// <summary>Crea la vista provisional.</summary>
    public PlaceholderView()
    {
        InitializeComponent();
    }

    /// <summary>Título mostrado.</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Mensaje mostrado.</summary>
    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>Glifo mostrado.</summary>
    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }
}
