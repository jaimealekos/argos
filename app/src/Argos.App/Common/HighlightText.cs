using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Argos.App.Common;

/// <summary>
/// Texto con la coincidencia de una búsqueda en negrita. El origen marca la coincidencia entre
/// corchetes, tal como la devuelve el índice FTS; el control los quita al pintar.
/// </summary>
public sealed class HighlightText : TextBlock
{
    /// <summary>Texto con las coincidencias entre corchetes.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(HighlightText),
        new PropertyMetadata(null, OnSourceChanged));

    /// <summary>Texto con las coincidencias entre corchetes.</summary>
    public string? Source
    {
        get => (string?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HighlightText)d).Render((string?)e.NewValue);

    private void Render(string? source)
    {
        Inlines.Clear();
        if (string.IsNullOrEmpty(source))
            return;

        int index = 0;
        while (index < source.Length)
        {
            int open = source.IndexOf('[', index);
            if (open < 0)
            {
                Inlines.Add(new Run(source[index..]));
                return;
            }

            if (open > index)
                Inlines.Add(new Run(source[index..open]));

            int close = source.IndexOf(']', open + 1);
            if (close < 0)
            {
                Inlines.Add(new Run(source[open..]));
                return;
            }

            Inlines.Add(new Run(source[(open + 1)..close]) { FontWeight = FontWeights.Bold });
            index = close + 1;
        }
    }
}
