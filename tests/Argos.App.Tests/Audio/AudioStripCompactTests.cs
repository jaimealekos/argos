using Argos.App.Audio;
using Xunit;

namespace Argos.App.Tests.Audio;

/// <summary>
/// Alto mínimo del reproductor de la vista previa (tarea 146): recién abierto, desde el micrófono de
/// la vista previa o de la miniatura, el reproductor mide 0 con la lista aún a su alto anterior y la
/// resta daba -131 o -89, que WPF rechaza como MinHeight.
/// </summary>
public class AudioStripCompactTests
{
    [Theory]
    [InlineData(0, 220, 8, 32)]
    [InlineData(40, 260, 8, 32)]
    public void Compact_NeverGoesNegative(double strip, double list, double top, double row)
    {
        Assert.True(AudioStrip.Compact(strip, list, top, row) >= 0);
    }

    [Fact]
    public void Compact_KeepsWaveformControlsAndOneNote()
    {
        // 300 de reproductor con 200 de lista: quedan 100 de onda y controles, más margen y una fila.
        Assert.Equal(140, AudioStrip.Compact(300, 200, 8, 32));
    }
}
