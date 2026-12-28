using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Argos.App.Shell;

/// <summary>
/// Logotipo animado: la película avanza un fotograma, entra el negativo, una barra de luz lo
/// revela y el niño da un saltito. En reposo es el mismo dibujo que el icono.
/// </summary>
public partial class BrandMark : UserControl
{
    private const double SceneMilliseconds = 3000;
    private const double HoleSpacing = 208;
    private const double FrameTravel = 800;
    private const double LightTravel = 780;
    private const double SunStart = 0.55;
    private const double ChildJump = -22;

    private static readonly KeySpline Advance = Frozen(0.5, 0, 0.15, 1);
    private static readonly KeySpline Sweep = Frozen(0.45, 0, 0.55, 1);
    private static readonly KeySpline Settle = Frozen(0.2, 0.7, 0.2, 1);
    private static readonly KeySpline EaseOut = Frozen(0, 0, 0.58, 1);
    private static readonly KeySpline EaseIn = Frozen(0.42, 0, 1, 1);

    private bool _playing;

    /// <summary>Crea el logotipo en reposo.</summary>
    public BrandMark() => InitializeComponent();

    /// <summary>Reproduce la escena una vez; no hace nada si ya está en marcha o Windows pide menos movimiento.</summary>
    public void Play()
    {
        if (_playing || !SystemParameters.ClientAreaAnimation)
            return;

        _playing = true;
        DoubleAnimationUsingKeyFrames holes = Scene(Hold(0, 0), Spline(0.3, -HoleSpacing, Advance));
        holes.Completed += (_, _) => _playing = false;

        Start(HolesShift, TranslateTransform.XProperty, holes);
        Start(PositiveShift, TranslateTransform.XProperty,
            Scene(Hold(0, 0), Spline(0.3, -FrameTravel, Advance), Hold(0.301, 0)));
        Start(NegativeLayer, OpacityProperty, Scene(Hold(0, 1), Hold(0.78, 0)));
        Start(NegativeShift, TranslateTransform.XProperty,
            Scene(Hold(0, FrameTravel), Spline(0.3, 0, Advance)));
        Start(CutShift, TranslateTransform.XProperty,
            Scene(Hold(0, 0), Hold(0.36, 0), Spline(0.76, LightTravel, Sweep)));
        Start(LightBarShift, TranslateTransform.XProperty,
            Scene(Hold(0, 0), Hold(0.36, 0), Spline(0.76, LightTravel, Sweep)));
        Start(LightBar, OpacityProperty,
            Scene(Hold(0, 0), Hold(0.34, 0), Linear(0.36, 1), Linear(0.76, 1), Linear(0.8, 0)));
        DoubleAnimationUsingKeyFrames sun =
            Scene(Hold(0, 1), Hold(0.3, SunStart), Hold(0.5, SunStart), Spline(0.9, 1, Settle));
        Start(SunScale, ScaleTransform.ScaleXProperty, sun);
        Start(SunScale, ScaleTransform.ScaleYProperty, sun);
        Start(ChildShift, TranslateTransform.YProperty,
            Scene(Hold(0, 0), Hold(0.6, 0), Spline(0.76, ChildJump, EaseOut), Spline(0.88, 0, EaseIn)));
    }

    private static void Start(IAnimatable target, DependencyProperty property, AnimationTimeline animation) =>
        target.BeginAnimation(property, animation);

    private static DoubleAnimationUsingKeyFrames Scene(params DoubleKeyFrame[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(SceneMilliseconds),
            FillBehavior = FillBehavior.Stop,
        };
        foreach (DoubleKeyFrame frame in frames)
            animation.KeyFrames.Add(frame);
        return animation;
    }

    private static DoubleKeyFrame Hold(double at, double value) => new DiscreteDoubleKeyFrame(value, At(at));

    private static DoubleKeyFrame Linear(double at, double value) => new LinearDoubleKeyFrame(value, At(at));

    private static DoubleKeyFrame Spline(double at, double value, KeySpline spline) =>
        new SplineDoubleKeyFrame(value, At(at), spline);

    private static KeyTime At(double fraction) =>
        KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(SceneMilliseconds * fraction));

    private static KeySpline Frozen(double x1, double y1, double x2, double y2)
    {
        var spline = new KeySpline(x1, y1, x2, y2);
        spline.Freeze();
        return spline;
    }
}
