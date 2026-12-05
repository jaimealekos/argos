using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Shell;

/// <summary>
/// Pantalla que quiere enterarse de que vuelve a estar visible para recargar solo si el catálogo
/// cambió mientras estaba oculta (docs/modulos/app-base.md).
/// </summary>
public interface IScreenActivation
{
    /// <summary>La pantalla vuelve a mostrarse; recarga su contenido si procede.</summary>
    void OnActivated();
}

/// <summary>
/// Contenedor de las pantallas de una colección: crea cada vista la primera vez y la reutiliza al
/// volver a ella, conservando su estado (árbol, rejilla, desplazamiento). Solo se reconstruyen
/// cuando cambia la colección, con <see cref="Reset"/>. Así volver a Carpetas desde otra pestaña
/// no recrea la vista ni recarga la rejilla.
/// </summary>
public sealed class ScreenHost
{
    private readonly Func<Screen, FrameworkElement> _create;
    private readonly Grid _panel = new();
    private readonly Dictionary<Screen, FrameworkElement> _views = new();
    private Screen? _current;

    /// <summary>Crea el contenedor; <paramref name="create"/> fabrica la vista de cada pantalla.</summary>
    public ScreenHost(Func<Screen, FrameworkElement> create)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
    }

    /// <summary>Panel que se coloca en la región de pantallas de la ventana principal.</summary>
    public Panel Panel => _panel;

    /// <summary>Número de vistas creadas hasta ahora; las pruebas lo usan para ver que no se recrean.</summary>
    internal int CreatedCount => _views.Count;

    /// <summary>Vista ya creada de una pantalla, o null si todavía no se ha mostrado.</summary>
    internal FrameworkElement? View(Screen screen) => _views.TryGetValue(screen, out FrameworkElement? view) ? view : null;

    /// <summary>
    /// Muestra la pantalla indicada. Si ya se había creado antes, la reutiliza tal cual y avisa a
    /// <see cref="IScreenActivation"/> —también si ya era la actual, para que consuma una petición
    /// de navegación nueva—; si es la primera vez, la crea (su <c>Loaded</c> la carga).
    /// </summary>
    public void Show(Screen screen)
    {
        bool reused = _views.TryGetValue(screen, out FrameworkElement? view);
        if (view is null)
        {
            view = _create(screen) ?? throw new InvalidOperationException($"La pantalla {screen} no se ha podido crear.");
            view.Visibility = Visibility.Collapsed;
            _views[screen] = view;
            _panel.Children.Add(view);
        }

        if (_current != screen)
        {
            foreach (UIElement child in _panel.Children)
                child.Visibility = Visibility.Collapsed;
            _current = screen;
        }

        view.Visibility = Visibility.Visible;

        if (reused && view is IScreenActivation activation)
            activation.OnActivated();
    }

    /// <summary>Oculta la pantalla actual sin destruirla (pantalla de Inicio).</summary>
    public void Hide()
    {
        foreach (UIElement child in _panel.Children)
            child.Visibility = Visibility.Collapsed;
        _current = null;
    }

    /// <summary>Retira y libera todas las vistas; al cambiar de colección o cerrarla.</summary>
    public void Reset()
    {
        // Cada vista suelta lo que no es WPF (WebView2 en Negativos) al cerrar la colección.
        foreach (UIElement child in _panel.Children)
            (child as IDisposable)?.Dispose();

        _panel.Children.Clear();
        _views.Clear();
        _current = null;
    }
}
