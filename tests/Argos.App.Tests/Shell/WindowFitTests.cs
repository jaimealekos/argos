using System.Windows;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>Colocación de la ventana principal: reglas puras en píxeles físicos.</summary>
public sealed class WindowFitTests
{
    private static readonly Size DefaultDip = new(1440, 900);
    private static readonly Size MinDip = new(760, 560);

    [Fact]
    public void Initial_OnSmallScreenAt100_FitsAndIsCentered()
    {
        var workArea = new Rect(0, 0, 1366, 728);

        Rect rect = WindowFit.Initial(workArea, DefaultDip, 1);

        Assert.Equal(workArea, rect);
    }

    [Fact]
    public void Initial_OnSmallScreenAt150_FitsAndMinIsReduced()
    {
        var workArea = new Rect(0, 0, 1366, 728);
        const double scale = 1.5;

        Rect rect = WindowFit.Initial(workArea, DefaultDip, scale);
        Size min = WindowFit.MinSize(MinDip, workArea, scale);

        Assert.True(rect.Width <= workArea.Width && rect.Height <= workArea.Height);
        Assert.Equal(760, min.Width, 6);
        Assert.Equal(728 / 1.5, min.Height, 6);
        Assert.True(min.Height < MinDip.Height);
    }

    [Fact]
    public void Initial_OnLargeScreen_IsDefaultSizeCentered()
    {
        var workArea = new Rect(0, 0, 2560, 1400);

        Rect rect = WindowFit.Initial(workArea, DefaultDip, 1);

        Assert.Equal(new Rect(560, 250, 1440, 900), rect);
    }

    [Fact]
    public void Initial_CentersClippedRectWithinOffsetWorkArea()
    {
        var workArea = new Rect(-1920, 40, 1366, 728);
        Rect rect = WindowFit.Initial(workArea, DefaultDip, 1);

        Assert.Equal(workArea.Left + (workArea.Width - rect.Width) / 2, rect.Left);
        Assert.Equal(workArea.Top + (workArea.Height - rect.Height) / 2, rect.Top);
        Assert.True(workArea.Contains(rect));
    }

    [Fact]
    public void MinSize_OnLargeWorkArea_KeepsDesignMin()
    {
        Size min = WindowFit.MinSize(MinDip, new Rect(0, 0, 2560, 1400), 1);

        Assert.Equal(MinDip, min);
    }

    [Fact]
    public void IsControllable_WithTopAtMinus86_IsFalse()
    {
        var workArea = new Rect(0, 0, 2560, 1400);

        Assert.False(WindowFit.IsControllable(new Rect(100, -86, 1200, 800), workArea, workArea, 1));
    }

    [Fact]
    public void IsControllable_WithButtonsOutsideRight_IsFalse()
    {
        var workArea = new Rect(0, 0, 2560, 1400);

        Assert.False(WindowFit.IsControllable(new Rect(1400, 100, 1200, 800), workArea, workArea, 1));
    }

    [Fact]
    public void IsControllable_WithButtonsBelow_IsFalse()
    {
        var workArea = new Rect(0, 0, 2560, 1400);

        Assert.False(WindowFit.IsControllable(new Rect(100, 1380, 1200, 800), workArea, workArea, 1));
    }

    [Fact]
    public void IsControllable_WithButtonsOnDisconnectedMonitor_IsFalse()
    {
        var workArea = new Rect(0, 0, 2560, 1400);

        Assert.False(WindowFit.IsControllable(new Rect(100, 100, 1200, 800), workArea, null, 1));
    }

    [Fact]
    public void IsControllable_WhenDockedSticksOutSevenPixels_IsTrue()
    {
        var workArea = new Rect(0, 0, 1920, 1040);

        Assert.True(WindowFit.IsControllable(new Rect(927, 50, 1000, 800), workArea, workArea, 1));
        Assert.True(WindowFit.IsControllable(new Rect(-7, 50, 1927, 800), workArea, workArea, 1));
    }

    [Fact]
    public void IsControllable_OnSecondMonitorWithNegativeCoordinates_IsTrue()
    {
        var secondWorkArea = new Rect(-1920, 0, 1920, 1040);

        Assert.True(WindowFit.IsControllable(new Rect(-1800, 100, 1200, 800),
            secondWorkArea, secondWorkArea, 1));
    }

    [Fact]
    public void IsControllable_WithButtonsOnAnotherMonitor_IsTrue()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var otherWorkArea = new Rect(1920, 0, 1920, 1040);
        var window = new Rect(900, 100, 1200, 800);

        Assert.True(WindowFit.IsControllable(window, workArea, otherWorkArea, 1));
    }

    [Fact]
    public void IsControllable_WhenWindowWiderOrTallerThanWorkArea_IsFalse()
    {
        var workArea = new Rect(0, 0, 1920, 1040);
        var tooWide = new Rect(1928 - 1940, 10, 1940, 800);
        var tooTall = new Rect(100, -8, 1200, 1100);

        Assert.False(WindowFit.IsControllable(tooWide, workArea, workArea, 1));
        Assert.False(WindowFit.IsControllable(tooTall, workArea, workArea, 1));
    }

    [Fact]
    public void IsControllable_ToleranceScalesWithDpi()
    {
        var workArea = new Rect(0, 0, 1920, 1080);
        // A 150 %, 8 DIP son 12 px: sobresale 10 px y aún cabe; 13 px ya no.
        var inside = new Rect(1920 - 1200 + 10, 100, 1200, 800);
        var outside = new Rect(1920 - 1200 + 13, 100, 1200, 800);

        Assert.True(WindowFit.IsControllable(inside, workArea, workArea, 1.5));
        Assert.False(WindowFit.IsControllable(outside, workArea, workArea, 1.5));
    }

    [Fact]
    public void ButtonsArea_IsTopRightZoneOfWindowScaled()
    {
        Rect buttons = WindowFit.ButtonsArea(new Rect(100, 50, 1000, 800), 1.5);

        Assert.Equal(new Rect(893, 50, 207, 48), buttons);
    }
}
