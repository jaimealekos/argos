using System.Windows.Input;
using Argos.Core.Model;

namespace Argos.App.Browser;

/// <summary>Acción de etiquetado que dispara un atajo de teclado (docs/modulos/app-navegador.md).</summary>
public readonly record struct TagShortcut(int? Rating, Pick? Pick, ColorLabel? Color);

/// <summary>
/// Traducción de los atajos de etiquetado de digiKam a la acción correspondiente, compartida por la
/// rejilla y el visor: Ctrl+0…5 estrellas, Alt+0…3 escoger, Ctrl+Alt+0…9 color.
/// </summary>
public static class TaggingShortcuts
{
    /// <summary>Estrella máxima que acepta Ctrl+0…5.</summary>
    public const int MaxRating = 5;

    /// <summary>Decisión máxima que acepta Alt+0…3.</summary>
    public const int MaxPick = 3;

    /// <summary>Color máximo que acepta Ctrl+Alt+0…9.</summary>
    public const int MaxColor = 9;

    /// <summary>Traduce la tecla y los modificadores a una acción, o false si no corresponde a ninguna.</summary>
    public static bool TryResolve(Key key, ModifierKeys modifiers, out TagShortcut shortcut)
    {
        shortcut = default;
        if (!TryDigit(key, out int digit))
            return false;

        bool control = (modifiers & ModifierKeys.Control) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        if (control && alt && digit <= MaxColor)
        {
            shortcut = new TagShortcut(null, null, (ColorLabel)digit);
            return true;
        }

        if (control && !alt && digit <= MaxRating)
        {
            shortcut = new TagShortcut(digit, null, null);
            return true;
        }

        if (alt && !control && digit <= MaxPick)
        {
            shortcut = new TagShortcut(null, (Pick)digit, null);
            return true;
        }

        return false;
    }

    private static bool TryDigit(Key key, out int digit)
    {
        digit = -1;
        if (key is >= Key.D0 and <= Key.D9)
            digit = key - Key.D0;
        else if (key is >= Key.NumPad0 and <= Key.NumPad9)
            digit = key - Key.NumPad0;
        return digit >= 0;
    }
}
