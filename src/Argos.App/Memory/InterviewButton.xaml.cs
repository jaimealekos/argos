using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Media.Animation;

namespace Argos.App.Memory;

/// <summary>
/// Botón «Entrevista» de la barra superior: en reposo parece una pestaña; grabando, una placa
/// roja animada con el nivel real del micrófono y el tiempo transcurrido.
/// </summary>
public partial class InterviewButton : UserControl
{
    private const double BarMaxHeight = 18;
    private const double BarMinHeight = 2;
    private const double DisabledOpacity = 0.4;
    private static readonly TimeSpan GradientCycle = TimeSpan.FromSeconds(2.4);
    private static readonly TimeSpan HaloCycle = TimeSpan.FromSeconds(1.2);
    private static readonly Brush SilentBar = new SolidColorBrush(Color.FromRgb(0xE0, 0xA1, 0x00));
    private static readonly Brush NormalBar = Brushes.White;

    private readonly SolidColorBrush _normalBackground = Brushes.Transparent;
    private InterviewController? _controller;
    private TranslateTransform? _gradientShift;
    private DropShadowEffect? _halo;
    private Rectangle[] _bars = Array.Empty<Rectangle>();
    private bool? _previewRecording;
    private bool _previewSilent;
    private string? _previewElapsed;
    private IReadOnlyList<float>? _previewBars;

    /// <summary>Crea el botón de entrevista.</summary>
    public InterviewButton()
    {
        InitializeComponent();
        _bars = new[] { Bar0, Bar1, Bar2, Bar3, Bar4 };
        SilentBar.Freeze();
        _halo = Plate.Effect as DropShadowEffect;
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => UpdateVisual();
        Unloaded += (_, _) => StopAnimations();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_controller is not null)
            _controller.PropertyChanged -= OnControllerPropertyChanged;

        _controller = e.NewValue as InterviewController;
        if (_controller is not null)
            _controller.PropertyChanged += OnControllerPropertyChanged;

        UpdateVisual();
    }

    private void OnControllerPropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateVisual();

    /// <summary>Solo pruebas visuales: pinta un estado concreto sin abrir una colección.</summary>
    internal void ShowPreview(bool recording, IReadOnlyList<float> bars, string elapsed, bool silent)
    {
        _previewRecording = recording;
        _previewBars = bars;
        _previewElapsed = elapsed;
        _previewSilent = silent;
        UpdateVisual();
    }

    private void UpdateVisual()
    {
        bool recording = _previewRecording ?? _controller?.IsRecording == true;
        NormalContent.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        RecordingContent.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = _controller?.ToolTipText;
        AutomationProperties.SetName(this, _controller?.AutomationName ?? "Entrevista");
        // Apagado en las pantallas sin foto (docs/modulos/notas-pantalla.md §6): se ve más tenue.
        Opacity = recording || _controller is null || _controller.CanStart ? 1 : DisabledOpacity;

        if (!recording)
        {
            StopAnimations();
            Plate.Background = _normalBackground;
            if (_halo is not null)
                _halo.Opacity = 0;
            TimerText.Text = "0:00";
            ResetBars(isSilent: false);
            return;
        }

        StartPlateAnimation();
        TimerText.Text = _previewElapsed ?? _controller?.ElapsedText ?? "0:00";
        ResetBars(_previewSilent || _controller?.IsSilent == true);
    }

    private void StartPlateAnimation()
    {
        if (Plate.Background is not LinearGradientBrush)
        {
            _gradientShift = new TranslateTransform();
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                RelativeTransform = _gradientShift,
            };
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xE5, 0x24, 0x2B), 0));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x7A, 0x59), 0.5));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(0xE5, 0x24, 0x2B), 1));
            Plate.Background = gradient;
        }

        _gradientShift ??= (Plate.Background as LinearGradientBrush)?.RelativeTransform as TranslateTransform;
        if (_gradientShift is not null && !_gradientShift.HasAnimatedProperties)
        {
            _gradientShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
            {
                From = -1,
                To = 1,
                Duration = GradientCycle,
                RepeatBehavior = RepeatBehavior.Forever,
            });
        }

        if (_halo is not null && !_halo.HasAnimatedProperties)
        {
            _halo.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation
            {
                From = 0.35,
                To = 0.8,
                Duration = HaloCycle,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
            });
        }
    }

    private void StopAnimations()
    {
        _gradientShift?.BeginAnimation(TranslateTransform.XProperty, null);
        _halo?.BeginAnimation(DropShadowEffect.OpacityProperty, null);
    }

    private void ResetBars(bool isSilent)
    {
        IReadOnlyList<float> levels = _previewBars ?? _controller?.Bars ?? Array.Empty<float>();
        for (int index = 0; index < _bars.Length; index++)
        {
            float value = index < levels.Count ? Math.Clamp(levels[index], 0f, 1f) : 0f;
            _bars[index].Height = BarMinHeight + value * (BarMaxHeight - BarMinHeight);
            _bars[index].Fill = isSilent ? SilentBar : NormalBar;
        }
    }
}
