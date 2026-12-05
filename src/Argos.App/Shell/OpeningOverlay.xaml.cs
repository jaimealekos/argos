using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Argos.App.Shell;

/// <summary>
/// Vista de <see cref="OpeningProgress"/> (tarea 145). Aparece solo si la apertura dura más de
/// <see cref="ShowDelay"/>, para que abrir una colección ya precargada no dé un parpadeo, y
/// mientras está a la vista mueve la barra con un temporizador.
/// </summary>
public partial class OpeningOverlay : UserControl
{
    /// <summary>Tiempo que espera la apertura antes de mostrar la pantalla de carga.</summary>
    internal static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>Cada cuánto se recalcula la barra.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(50);

    private readonly DispatcherTimer _timer;
    private DateTime _activeSince;
    private OpeningProgress? _progress;

    /// <summary>Crea la vista.</summary>
    public OpeningOverlay()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TickInterval };
        _timer.Tick += (_, _) => OnTick();
        DataContextChanged += (_, _) => Attach(DataContext as OpeningProgress);
    }

    private void Attach(OpeningProgress? progress)
    {
        if (_progress is not null)
            _progress.PropertyChanged -= OnProgressChanged;
        _progress = progress;
        if (_progress is not null)
            _progress.PropertyChanged += OnProgressChanged;
        UpdateActive();
    }

    private void OnProgressChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OpeningProgress.IsActive))
            UpdateActive();
    }

    private void UpdateActive()
    {
        if (_progress?.IsActive == true)
        {
            _activeSince = DateTime.UtcNow;
            _timer.Start();
            return;
        }

        _timer.Stop();
        Hide();
    }

    private void OnTick()
    {
        if (_progress is null)
            return;

        _progress.Tick();
        if (Visibility != Visibility.Visible && DateTime.UtcNow - _activeSince >= ShowDelay)
            Show();
    }

    /// <summary>Muestra la pantalla de carga sin esperar el retraso (pruebas visuales).</summary>
    internal void Show()
    {
        Visibility = Visibility.Visible;
        if (FindResource("Opening.Pulse") is Storyboard pulse)
            pulse.Begin(Shine, isControllable: true);
    }

    private void Hide()
    {
        if (FindResource("Opening.Pulse") is Storyboard pulse)
            pulse.Stop(Shine);
        Visibility = Visibility.Collapsed;
    }
}
