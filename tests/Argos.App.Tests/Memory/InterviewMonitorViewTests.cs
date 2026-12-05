using Argos.App.Memory;
using Argos.Core.Audio;
using Xunit;

namespace Argos.App.Tests.Memory;

/// <summary>Tarea 163, módulo 4: escala de las barras y pasos del eje de tiempo del monitor.</summary>
public class InterviewMonitorViewTests
{
    [Theory]
    [InlineData(0f, 0.0)]
    [InlineData(1f, 52.0)]
    [InlineData(0.5f, 46.2)] // -6 dB, comprobación orientativa de la escala logarítmica
    public void BarHeight_ScalesLogarithmically(float peak, double expected)
    {
        double height = InterviewMonitorView.BarHeight(peak, 52);

        Assert.InRange(height, expected - (expected == 0 ? 0 : 1), expected + (expected == 0 ? 0 : 1));
    }

    [Fact]
    public void BarHeight_AtFloorDb_IsZero()
    {
        float peak = (float)Math.Pow(10, InterviewMonitorView.FloorDb / 20.0);

        Assert.Equal(0, InterviewMonitorView.BarHeight(peak, 52));
    }

    [Fact]
    public void BarHeight_AtHalfFloorDb_IsHalfOfMax()
    {
        float peak = (float)Math.Pow(10, (InterviewMonitorView.FloorDb / 2) / 20.0);

        double height = InterviewMonitorView.BarHeight(peak, 52);

        Assert.InRange(height, 25, 27);
    }

    [Fact]
    public void BarHeight_JustAboveFloor_KeepsOneVisiblePixel()
    {
        float peak = (float)Math.Pow(10, -53.9 / 20.0);

        Assert.Equal(1, InterviewMonitorView.BarHeight(peak, 52));
    }

    [Fact]
    public void BarHeight_AboveFloor_KeepsOnePixelAtLowLevels()
    {
        Assert.Equal(1, InterviewMonitorView.BarHeight(0.002f, 52));
    }


    [Fact]
    public void GetSegments_IncludesGapBeforeFirstPhotoAndKeepsPhotoSegments()
    {
        var photos = new[]
        {
            new InterviewPhotoEvent(10_000, 1, "A/1.jpg"),
            new InterviewPhotoEvent(20_000, 2, "B/2.jpg"),
        };

        IReadOnlyList<InterviewMonitorView.MonitorSegment> segments =
            InterviewMonitorView.GetSegments(photos, 30_000);

        Assert.Equal(3, segments.Count);
        Assert.Null(segments[0].PhotoId);
        Assert.Equal((0L, 10_000L), (segments[0].StartMs, segments[0].EndMs));
        Assert.Equal(1, segments[1].PhotoId);
        Assert.Equal((10_000L, 20_000L), (segments[1].StartMs, segments[1].EndMs));
        Assert.Equal(2, segments[2].PhotoId);
        Assert.Equal((20_000L, 30_000L), (segments[2].StartMs, segments[2].EndMs));
    }

    [Fact]
    public void GetSegments_ClipsEventsToDuration()
    {
        var photos = new[]
        {
            new InterviewPhotoEvent(0, 1, "A/1.jpg"),
            new InterviewPhotoEvent(5_000, 2, "B/2.jpg"),
        };

        IReadOnlyList<InterviewMonitorView.MonitorSegment> segments =
            InterviewMonitorView.GetSegments(photos, 3_000);

        InterviewMonitorView.MonitorSegment only = Assert.Single(segments);
        Assert.Equal(1, only.PhotoId);
        Assert.Equal((0L, 3_000L), (only.StartMs, only.EndMs));
    }

    [Fact]
    public void GetSegments_KeepsShortSegment()
    {
        var photos = new[]
        {
            new InterviewPhotoEvent(0, 1, "A/1.jpg"),
            new InterviewPhotoEvent(500, 2, "B/2.jpg"),
        };

        IReadOnlyList<InterviewMonitorView.MonitorSegment> segments =
            InterviewMonitorView.GetSegments(photos, 1_000);

        Assert.Equal(2, segments.Count);
        Assert.Equal(500, segments[0].EndMs - segments[0].StartMs);
        Assert.Equal(1, segments[0].PhotoId);
    }

    [Fact]
    public void GetSegments_WithoutPhotoHasNoIdAndNoPath()
    {
        var photos = new[] { new InterviewPhotoEvent(0, null, null) };

        IReadOnlyList<InterviewMonitorView.MonitorSegment> segments =
            InterviewMonitorView.GetSegments(photos, 1_000);

        InterviewMonitorView.MonitorSegment only = Assert.Single(segments);
        Assert.Null(only.PhotoId);
        Assert.Null(only.RelPath);
        Assert.Equal((0L, 1_000L), (only.StartMs, only.EndMs));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(600)]
    [InlineData(900)]
    [InlineData(1200)]
    [InlineData(2000)]
    public void TickStepMs_LeavesBetweenFourAndTenMarks(int width)
    {
        for (long span = 5_000; span <= 8 * 3_600_000L; span += 1_000)
        {
            long step = InterviewMonitorView.TickStepMs(span, width);
            long marks = span / step;

            Assert.InRange(marks, 4, 10);
        }
    }

    [Fact]
    public void TickStepMs_UsesCoarserStepsForLongerSessions()
    {
        long shortStep = InterviewMonitorView.TickStepMs(60_000, 900);
        long longStep = InterviewMonitorView.TickStepMs(8 * 3_600_000L, 900);

        Assert.True(longStep > shortStep);
    }
}
