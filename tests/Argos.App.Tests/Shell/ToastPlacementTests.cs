using System.Windows;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Colocación del aviso abajo a la derecha dentro de la ventana de Argos (tarea 122).</summary>
public sealed class ToastPlacementTests
{
    [Fact]
    public void Placement_IsBottomRightInsideArea()
    {
        Point place = DialogService.ToastPlacement(new Rect(100, 50, 1200, 800), new Size(300, 60), 24);

        Assert.Equal(100 + 1200 - 300 - 24, place.X);
        Assert.Equal(50 + 800 - 60 - 24, place.Y);
    }

    [Fact]
    public void Placement_InWideMonitorWindow_StaysInsideWindowNotScreenCorner()
    {
        // Ventana a la izquierda de un monitor de 5120 px: el aviso no se va al borde del monitor.
        Point place = DialogService.ToastPlacement(new Rect(0, 0, 1600, 1000), new Size(320, 50), 24);

        Assert.True(place.X + 320 <= 1600);
    }

    [Fact]
    public void Placement_ToastLargerThanArea_SticksToTopLeft()
    {
        Point place = DialogService.ToastPlacement(new Rect(10, 20, 200, 40), new Size(500, 90), 24);

        Assert.Equal(10, place.X);
        Assert.Equal(20, place.Y);
    }
}
