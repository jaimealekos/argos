using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Settings;

namespace Argos.App;

/// <summary>
/// Arranque de Argos: instancia única, tema, ventana principal, pantalla de Inicio y registro de los
/// errores no controlados.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\Argos.SingleInstance";
    private static readonly object LogSync = new();

    private Mutex? _mutex;
    private AppServices? _services;
    private ErrorThrottle? _errorThrottle;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Ya hay una instancia: se le pide que se ponga al frente y esta se cierra.
            NativeMethods.Broadcast(NativeMethods.RegisterWindowMessage("Argos.ShowWindow"));
            Shutdown();
            return;
        }

        Trace.Listeners.Add(new TraceLogListener(WriteLog));
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        var store = new AppSettingsStore(AppSettingsStore.DefaultPath);
        _services = new AppServices(store, new DialogService());
        _errorThrottle = new ErrorThrottle(TimeSpan.FromSeconds(_services.Settings.ErrorDialogWindowSeconds));
        Argos.App.Browser.BrowserModule.Register();
        Argos.App.Memory.MemoryModule.Register();
        Argos.App.People.PeopleModule.Register();
        Argos.App.Viewer.ViewerModule.Register();
        Argos.App.Faces.FacesModule.Register();
        Argos.App.Map.MapModule.Register();
        Argos.App.Negatives.NegativesModule.Register();
        Argos.App.AudioNotes.AudioNotesModule.Register();

        ThemeManager.Apply(this, _services.Settings.Theme);

        var shell = new ShellViewModel(_services);
        var window = new MainWindow(_services, shell);
        MainWindow = window;
        window.Show();
        StartPrefetch(_services);
    }

    /// <summary>
    /// Abre por adelantado la última colección que se abrió (LastCollectionPath) o, si no hay
    /// ninguna, la primera del orden fijo de la portada, mientras el usuario mira la pantalla
    /// inicial. Si no hay ninguna, no hace nada.
    /// </summary>
    private static void StartPrefetch(AppServices services)
    {
        string? path = services.Settings.LastCollectionPath ?? services.Settings.Collections.FirstOrDefault()?.Path;
        if (!string.IsNullOrWhiteSpace(path))
            services.StartPrefetch(path);
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        // La ventana ya esperó al cierre; esto cubre salidas sin pasar por ella (fin de sesión).
        _services?.CloseCollectionAsync().GetAwaiter().GetResult();
        _services?.DisposeWhisperModel();
        _services?.DisposePlayback();

        try
        {
            _mutex?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // El mutex ya no era nuestro.
        }

        _mutex?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Siempre al registro. El diálogo se limita: un mismo error repetido dentro de la ventana
        // (o cualquiera mientras ya hay uno abierto) se silencia y solo se cuenta en el registro.
        Log("Error no controlado", e.Exception);
        e.Handled = true;

        ErrorThrottle throttle = _errorThrottle ??= new ErrorThrottle();
        ErrorThrottle.Decision decision = throttle.Decide(ErrorThrottle.KeyFor(e.Exception));
        if (decision.Suppressed > 0)
            LogSuppressed(throttle, decision.Suppressed);

        if (!decision.Show)
            return;

        try
        {
            _services?.Dialogs.ShowError("Algo ha fallado",
                $"{e.Exception.Message.TrimEnd('.')}. Tus fotos y datos no se han tocado.");
        }
        finally
        {
            int suppressed = throttle.DialogClosed();
            if (suppressed > 0)
                LogSuppressed(throttle, suppressed);
        }
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // Un fallo fatal no permite avisar al usuario: al menos queda escrito en el registro.
        Exception exception = e.ExceptionObject as Exception
            ?? new InvalidOperationException($"Error fatal sin excepción: {e.ExceptionObject}");
        Log("Error fatal no controlado", exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log("Error en segundo plano", e.Exception);
        e.SetObserved();
    }

    private static void Log(string context, Exception exception) => WriteLog($"{context}: {exception}");

    private static void LogSuppressed(ErrorThrottle throttle, int count) =>
        WriteLog($"Errores repetidos silenciados: {count} (ventana de {throttle.Window.TotalSeconds:0} s).");

    /// <summary>Añade una línea al registro del día en %LOCALAPPDATA%\Argos\logs.</summary>
    internal static void WriteLog(string message)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "logs");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"argos-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log");
            // Los avisos llegan desde hilos de fondo a la vez: sin cerrojo, el fichero ocupado
            // haría perder líneas.
            lock (LogSync)
                File.AppendAllText(file, $"[{DateTime.Now:O}] {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Si ni el registro funciona, no se puede hacer más.
        }
    }
}
