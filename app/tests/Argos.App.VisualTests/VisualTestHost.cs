using System.Windows;
using System.Windows.Threading;
using Argos.App.Common;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Hilo STA único y compartido por todas las pruebas visuales: crea UNA <see cref="Application"/>
/// (WPF solo permite una por AppDomain) con su bucle de mensajes, fusiona una vez los recursos de
/// `App.xaml` y despacha ahí el trabajo de interfaz. Se apaga en <see cref="Dispose"/>.
/// </summary>
public sealed class VisualTestHost : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();

    /// <summary>Arranca el hilo STA y espera a que la aplicación esté lista.</summary>
    public VisualTestHost()
    {
        _thread = new Thread(ThreadMain) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    /// <summary>La única Application del proceso de pruebas.</summary>
    public Application App { get; private set; } = null!;

    /// <summary>Despachador del hilo STA compartido.</summary>
    public Dispatcher Dispatcher { get; private set; } = null!;

    /// <summary>Ejecuta una acción en el hilo STA (propaga excepciones).</summary>
    public void Run(Action action) => Dispatcher.Invoke(action);

    private void ThreadMain()
    {
        Dispatcher = Dispatcher.CurrentDispatcher;
        App = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        MergeResources(App);
        _ready.Set();
        Dispatcher.Run();
    }

    /// <summary>Fusiona los mismos diccionarios que `App.xaml` y sus convertidores.</summary>
    private static void MergeResources(Application app)
    {
        foreach (string path in new[]
        {
            "Theme/Colors.Dark.xaml", "Theme/Colors.Shared.xaml", "Theme/Metrics.xaml",
            "Theme/Typography.xaml", "Theme/Icons.xaml", "Theme/Controls.xaml",
        })
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Argos;component/{path}", UriKind.Absolute),
            });
        }

        app.Resources["Argos.BoolToVisibility"] = new BoolToVisibilityConverter();
        app.Resources["Argos.BoolToVisibilityInverted"] = new BoolToVisibilityConverter { Invert = true };
        app.Resources["Argos.NullToVisibility"] = new NullToVisibilityConverter();
        app.Resources["Argos.NullToVisibilityInverted"] = new NullToVisibilityConverter { Invert = true };
        app.Resources["Argos.NullToStarWidth"] = new NullToStarWidthConverter();
        app.Resources["Argos.ScreenToVisibility"] = new ScreenToVisibilityConverter();
        app.Resources["Argos.InverseBool"] = new InverseBoolConverter();
        app.Resources["Argos.DensityToLength"] = new DensityToLengthConverter();
        app.Resources["Argos.RatingAtLeast"] = new RatingAtLeastConverter();

        foreach (ResourceDictionary dictionary in app.Resources.MergedDictionaries)
            _ = dictionary.Count;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispatcher.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(10));
        _ready.Dispose();
    }
}

/// <summary>Colección de las pruebas visuales: serie y con un único hilo STA compartido.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class VisualTestCollection : ICollectionFixture<VisualTestHost>
{
    /// <summary>Nombre de la colección.</summary>
    public const string Name = "Argos.App.VisualTests";
}
