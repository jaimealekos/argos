using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Argos.App.Common;

/// <summary>
/// Comportamiento adjunto para que la rueda del ratón desplace una columna entera aunque el puntero
/// esté sobre una lista anidada que no tiene desplazamiento propio (tarea 69). Se aplica al
/// <see cref="ScrollViewer"/> exterior: si el elemento bajo el puntero no puede moverse en ese
/// sentido, la rueda mueve la columna; si puede, la deja para él.
/// </summary>
public static class ScrollBubbling
{
    /// <summary>Activa el comportamiento en el <see cref="ScrollViewer"/> indicado.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ScrollBubbling),
        new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>Devuelve si el comportamiento está activo en el elemento.</summary>
    public static bool GetIsEnabled(DependencyObject element)
    {
        if (element is null)
            throw new ArgumentNullException(nameof(element));
        return (bool)element.GetValue(IsEnabledProperty);
    }

    /// <summary>Activa o desactiva el comportamiento en el elemento.</summary>
    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        if (element is null)
            throw new ArgumentNullException(nameof(element));
        element.SetValue(IsEnabledProperty, value);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer)
            throw new ArgumentException("ScrollBubbling.IsEnabled solo se puede aplicar a un ScrollViewer.", nameof(d));

        viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true)
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer viewer)
            return;

        // Una lista anidada que sí puede moverse en ese sentido conserva la rueda.
        if (HasScrollableChild(viewer, e.OriginalSource as DependencyObject, e.Delta))
            return;

        if (viewer.ScrollableHeight <= 0)
            return;

        int notches = Math.Max(1, Math.Abs(e.Delta) / Mouse.MouseWheelDeltaForOneLine);
        int linesPerNotch = Math.Max(1, SystemParameters.WheelScrollLines);
        for (int notch = 0; notch < notches; notch++)
        {
            for (int line = 0; line < linesPerNotch; line++)
            {
                if (e.Delta > 0)
                    viewer.LineUp();
                else
                    viewer.LineDown();
            }
        }

        e.Handled = true;
    }

    /// <summary>Hay un <see cref="ScrollViewer"/> interior, bajo el puntero, que puede moverse hacia donde gira la rueda.</summary>
    private static bool HasScrollableChild(ScrollViewer viewer, DependencyObject? source, int delta)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, viewer))
        {
            if (current is ScrollViewer inner && inner.ScrollableHeight > 0)
            {
                if (delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight)
                    return true;
            }

            current = current is Visual visual ? VisualTreeHelper.GetParent(visual) : null;
        }

        return false;
    }
}
