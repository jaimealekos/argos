using System.Diagnostics;
using System.Windows.Threading;
using Argos.App.Shell;

namespace Argos.App.Browser;

/// <summary>
/// Lanza tareas de fondo sin bloquear el hilo de interfaz, pero observando su resultado: si fallan,
/// se registran y se avisa al usuario en vez de perderse silenciosamente.
/// </summary>
internal static class BackgroundTask
{
    /// <summary>Observa <paramref name="task"/>; un fallo se registra y se muestra como error.</summary>
    public static void Run(Task task, AppServices services, string title, string message)
    {
        if (task is null || task.IsCompletedSuccessfully)
            return;

        _ = Observe(task, services, title, message);
    }

    /// <summary>
    /// Ejecuta <paramref name="work"/> fuera del hilo de interfaz. Sin despachador (pruebas) se
    /// ejecuta en el hilo que llama: así ninguna lectura queda viva en segundo plano mientras la
    /// prueba usa el catálogo, cuya conexión no es segura entre hilos (tarea 44).
    /// </summary>
    public static Task<T> OffUiAsync<T>(Dispatcher? dispatcher, Func<T> work) =>
        dispatcher is null ? Task.FromResult(work()) : Task.Run(work);

    /// <summary>
    /// Ejecuta una tarea asíncrona fuera del hilo de interfaz. Sin despachador (pruebas) se sigue
    /// en el hilo que llama, por el mismo motivo que la versión síncrona.
    /// </summary>
    public static Task<T> OffUiAsync<T>(Dispatcher? dispatcher, Func<Task<T>> work) =>
        dispatcher is null ? work() : Task.Run(work);

    private static async Task Observe(Task task, AppServices services, string title, string message)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(ex, services, title, message);
        }
    }

    /// <summary>
    /// Ejecuta <paramref name="action"/> observando su fallo: se registra y se avisa al usuario.
    /// Para tareas que la vista espera con `await` (p. ej. recargas de un ViewModel).
    /// </summary>
    public static async Task GuardAsync(Func<Task> action, AppServices services, string title, string message)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(ex, services, title, message);
        }
    }

    private static void Report(Exception ex, AppServices services, string title, string message)
    {
        Trace.TraceWarning($"{title}: {ex.Message}");
        services.Dialogs.ShowError(title, $"{message}: {ex.Message}");
    }
}
