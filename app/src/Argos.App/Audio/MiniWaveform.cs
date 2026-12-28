using System.Windows;
using System.Windows.Media;
using Argos.Core.Audio;

namespace Argos.App.Audio;

/// <summary>La misma onda en 24 px, sin interacción, para las filas de la lista de notas.</summary>
public sealed class MiniWaveform : FrameworkElement
{
    /// <summary>Onda a pintar.</summary>
    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(
        nameof(Peaks), typeof(WaveformPeaks), typeof(MiniWaveform),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Crea la onda compacta.</summary>
    public MiniWaveform()
    {
        IsHitTestVisible = false;
        System.Windows.Automation.AutomationProperties.SetName(this, "Forma de onda de la nota");
    }

    /// <summary>Onda.</summary>
    public WaveformPeaks? Peaks
    {
        get => (WaveformPeaks?)GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        Brush brush = (Brush)(TryFindResource("Argos.Brush.Audio.Pending") ?? Brushes.Gray);
        if (Peaks is null)
        {
            dc.DrawRectangle(brush, null, new Rect(0, height / 2 - 1, width, 2));
            return;
        }

        int bars = WaveformGeometry.BarCount(width);
        double middle = height / 2;
        double maxHalf = Math.Max(1, middle - 1);
        for (int index = 0; index < bars; index++)
        {
            (float min, float max) = Peaks.Bucket(index, bars);
            double x = index * (WaveformGeometry.BarWidth + WaveformGeometry.BarGap);
            double top = middle - Math.Max(1, Math.Abs(max) * maxHalf);
            double bottom = middle + Math.Max(1, Math.Abs(min) * maxHalf);
            dc.DrawRectangle(brush, null, new Rect(x, top, WaveformGeometry.BarWidth, Math.Max(1, bottom - top)));
        }
    }
}
