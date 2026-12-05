using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Argos.App.Shell;

namespace Argos.App.Viewer;

/// <summary>
/// Punto de enganche del módulo `app-visor`. No registra ninguna pantalla: el visor es una
/// ventana a pantalla completa que abren el navegador y la mesa de caras con <see cref="Open"/>.
/// </summary>
public static class ViewerModule
{
    /// <summary>
    /// Costura de prueba: activa la ventana y le pasa el foco del teclado. Por defecto lo hace de
    /// verdad; las pruebas la sustituyen para comprobarlo sin abrir ventanas.
    /// </summary>
    internal static Action<Window, IInputElement?>? ActivationHook { get; set; }

    /// <summary>
    /// Tiempo tras mostrarse en el que, si la ventana principal de Argos le quita la activación,
    /// el visor la recupera: el final del doble clic de la vista previa podía devolverla a la
    /// ventana principal y dejar el visor sin teclado (tarea 142).
    /// </summary>
    internal static readonly TimeSpan FocusGuard = TimeSpan.FromSeconds(1.5);

    /// <summary>Punto de enganche del módulo; se mantiene para el arranque.</summary>
    public static void Register()
    {
    }

    /// <summary>Abre el visor sobre una lista de fotos, empezando por <paramref name="startIndex"/>
    /// y, si se indica, con la cara <paramref name="highlightFaceId"/> resaltada. Con
    /// <paramref name="addFace"/> deja las caras visibles para dibujar una nueva (Mayús + arrastrar).</summary>
    public static void Open(AppServices services, IReadOnlyList<long> photoIds, int startIndex = 0,
        long? highlightFaceId = null, bool addFace = false)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));
        if (photoIds is null || photoIds.Count == 0)
            return;

        var viewModel = new ViewerViewModel(services, photoIds, startIndex);
        var window = new ViewerWindow(services, viewModel, photoIds, highlightFaceId, addFace);
        viewModel.CloseRequested += (_, _) => window.Close();

        // Al terminar de mostrarse: primer plano y foco del teclado en el lienzo, que no consume
        // flechas (los botones y la tira sí podrían quedarse las teclas).
        window.ContentRendered += (_, _) =>
        {
            ActivateAndFocus(window, window.FocusTarget);
            GuardActivation(window, DateTime.UtcNow);
        };

        if (Application.Current?.MainWindow is { IsLoaded: true } owner)
            window.Owner = owner;

        // El visor se abre a mitad del doble clic. Si se muestra aquí mismo, el final del gesto
        // devuelve la activación a la ventana principal y el teclado no llega al visor; se deja
        // para cuando acabe el evento de entrada.
        Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(window.Show));
    }

    /// <summary>
    /// Si en <see cref="FocusGuard"/> otra ventana de Argos (la principal) se queda la activación,
    /// el visor la recupera y lo anota en el registro con la ventana y el elemento que la tomaron.
    /// Una ventana de otro programa no se toca: el usuario cambió de programa.
    /// </summary>
    private static void GuardActivation(ViewerWindow window, DateTime shownAt)
    {
        void OnDeactivated(object? sender, EventArgs e)
        {
            if (DateTime.UtcNow - shownAt > FocusGuard)
            {
                window.Deactivated -= OnDeactivated;
                return;
            }

            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                Window? thief = Application.Current?.Windows.OfType<Window>().FirstOrDefault(item => item.IsActive);
                if (thief is null || thief == window || !window.IsVisible)
                    return;

                App.WriteLog($"Visor: {thief.GetType().Name} le quitó la activación al abrirse "
                    + $"(foco en {Keyboard.FocusedElement?.GetType().Name ?? "nada"}); se recupera.");
                ActivateAndFocus(window, window.FocusTarget);
            }));
        }

        window.Deactivated += OnDeactivated;
        window.Closed += (_, _) => window.Deactivated -= OnDeactivated;
    }

    /// <summary>Activa la ventana y lleva el foco del teclado al elemento indicado.</summary>
    internal static void ActivateAndFocus(Window window, IInputElement? focusTarget)
    {
        if (ActivationHook is { } hook)
        {
            hook(window, focusTarget);
            return;
        }

        window.Activate();
        if (focusTarget is not null)
            Keyboard.Focus(focusTarget);
    }
}
