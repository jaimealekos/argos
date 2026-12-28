using System.Windows;
using Argos.App.Shell;

namespace Argos.App.Common;

/// <summary>
/// Punto de enganche de navegación: cada módulo <c>app-*</c> registra aquí la vista de su pantalla.
/// Sin registro, se muestra una vista provisional vacía.
/// </summary>
public static class ScreenRegistry
{
    private static readonly Dictionary<Screen, Func<AppServices, FrameworkElement>> Factories = new();
    private static readonly object Sync = new();

    /// <summary>Registra (o sustituye) la vista de una pantalla.</summary>
    public static void Register(Screen screen, Func<AppServices, FrameworkElement> factory)
    {
        if (factory is null)
            throw new ArgumentNullException(nameof(factory));

        lock (Sync)
            Factories[screen] = factory;
    }

    /// <summary>Crea la vista registrada para una pantalla, o la provisional si no hay ninguna.</summary>
    public static FrameworkElement Create(Screen screen, AppServices services)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));

        lock (Sync)
        {
            if (Factories.TryGetValue(screen, out Func<AppServices, FrameworkElement>? factory))
                return factory(services);
        }

        return CreatePlaceholder(screen);
    }

    private static PlaceholderView CreatePlaceholder(Screen screen) => screen switch
    {
        Screen.Browser => new PlaceholderView
        {
            Title = "Carpetas",
            Message = "Aquí aparecerá la rejilla de miniaturas de la colección.",
            Glyph = "\uE8B7",
        },
        Screen.People => new PlaceholderView
        {
            Title = "Personas",
            Message = "Cuando pongas nombre a las caras de las fotos, aparecerán aquí.",
            Glyph = "\uE716",
        },
        Screen.Timeline => new PlaceholderView
        {
            Title = "Línea temporal",
            Message = "Aquí se verán los años y las décadas con sus fotos.",
            Glyph = "\uE787",
        },
        Screen.Faces => new PlaceholderView
        {
            Title = "Caras",
            Message = "Aquí se agruparán las caras para ponerles nombre.",
            Glyph = "\uE8D4",
        },
        Screen.Map => new PlaceholderView
        {
            Title = "Mapa",
            Message = "Aquí se verá dónde se hizo cada foto.",
            Glyph = "\uE800",
        },
        Screen.Negatives => new PlaceholderView
        {
            Title = "Negativos",
            Message = "Aquí aparecerá Almendros con los carretes de esta colección.",
            Glyph = "\uE8B2",
        },
        _ => new PlaceholderView
        {
            Title = "Argos",
            Message = "Elige una colección para empezar.",
            Glyph = "\uE8F1",
        },
    };
}
