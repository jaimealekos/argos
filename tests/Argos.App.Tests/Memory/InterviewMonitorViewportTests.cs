using System.Collections.Generic;
using Argos.App.Memory;
using Xunit;

namespace Argos.App.Tests.Memory;

/// <summary>Tarea 163, módulo 3: ventana de tiempo del monitor de la entrevista.</summary>
public class InterviewMonitorViewportTests
{
    [Theory]
    [InlineData(0L, 10_000L)]
    [InlineData(8_000L, 10_000L)]
    [InlineData(9_000L, 10_000L)]
    [InlineData(9_100L, 20_000L)]
    [InlineData(570_000L, 900_000L)]        // 9 min 30 s
    [InlineData(9_000_000L, 14_400_000L)]   // 2 h 30 min
    [InlineData(36_000_000L, 43_200_000L)]  // 10 h
    [InlineData(39_600_000L, 86_400_000L)]  // 11 h
    public void Update_InWholeSession_PicksFirstStepWithHeadroom(long durationMs, long expectedSpanMs)
    {
        var viewport = new InterviewMonitorViewport();

        viewport.Update(durationMs);

        Assert.Equal(MonitorFollowMode.WholeSession, viewport.Mode);
        Assert.Equal(0, viewport.StartMs);
        Assert.Equal(expectedSpanMs, viewport.SpanMs);
    }

    [Fact]
    public void Update_ChangesSpanOnlyWhenCrossingAThreshold()
    {
        var viewport = new InterviewMonitorViewport();
        var spans = new List<long>();
        long previous = -1;

        for (long durationMs = 0; durationMs <= 300_000; durationMs += 100)
        {
            viewport.Update(durationMs);
            if (viewport.SpanMs != previous)
            {
                spans.Add(viewport.SpanMs);
                previous = viewport.SpanMs;
            }
        }

        Assert.Equal(
            new long[] { 10_000, 20_000, 30_000, 60_000, 120_000, 300_000, 600_000 },
            spans);
    }

    [Fact]
    public void ZoomAt_HalfInTenMinuteSession_GoesLiveAndKeepsEndAtLive()
    {
        var viewport = new InterviewMonitorViewport();
        viewport.Update(600_000);

        viewport.ZoomAt(0.5, 1.0, 600_000);

        Assert.Equal(MonitorFollowMode.Live, viewport.Mode);
        Assert.Equal(450_000, viewport.SpanMs);
        Assert.True(viewport.EndMs >= 600_000);
    }

    [Fact]
    public void Update_InLive_MovesStartByElapsedDeltaAndKeepsSpan()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        long start = viewport.StartMs;
        long span = viewport.SpanMs;

        viewport.Update(605_000);

        Assert.Equal(MonitorFollowMode.Live, viewport.Mode);
        Assert.Equal(span, viewport.SpanMs);
        Assert.Equal(start + 5_000, viewport.StartMs);
    }

    [Fact]
    public void Update_InLiveWithOneMinuteSpanWhenSessionFits_SwitchesToWholeSession()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 60_000);

        viewport.Update(30_000);

        Assert.Equal(MonitorFollowMode.WholeSession, viewport.Mode);
        Assert.Equal(0, viewport.StartMs);
        Assert.Equal(60_000, viewport.SpanMs);
    }

    [Fact]
    public void Pan_FromLive_GoesManualStopsFollowingAndGoLiveReturns()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        long liveStart = viewport.StartMs;

        viewport.Pan(-60_000, 600_000);

        Assert.Equal(MonitorFollowMode.Manual, viewport.Mode);
        Assert.Equal(liveStart - 60_000, viewport.StartMs);

        long manualStart = viewport.StartMs;
        viewport.Update(700_000);

        Assert.Equal(manualStart, viewport.StartMs);

        viewport.GoLive(700_000);

        Assert.Equal(MonitorFollowMode.Live, viewport.Mode);
        Assert.Equal(700_000 - 270_000, viewport.StartMs);
        Assert.True(viewport.EndMs >= 700_000);
    }

    [Fact]
    public void ZoomAt_ClampsSpanAndStart()
    {
        var viewport = new InterviewMonitorViewport();
        viewport.Update(600_000);

        viewport.ZoomAt(10.0, 1.0, 600_000);

        Assert.Equal(MonitorFollowMode.WholeSession, viewport.Mode);
        Assert.Equal(900_000, viewport.SpanMs);
        Assert.Equal(0, viewport.StartMs);

        viewport.ZoomAt(0.0001, 0.5, 600_000);

        Assert.Equal(InterviewMonitorViewport.MinSpanMs, viewport.SpanMs);
        Assert.True(viewport.StartMs >= 0);
    }

    [Fact]
    public void ShowWholeSession_FromManual_ReturnsToAutomaticZoomOut()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        viewport.Pan(-60_000, 600_000);
        Assert.Equal(MonitorFollowMode.Manual, viewport.Mode);

        viewport.ShowWholeSession(600_000);

        Assert.Equal(MonitorFollowMode.WholeSession, viewport.Mode);
        Assert.Equal(0, viewport.StartMs);
        Assert.Equal(900_000, viewport.SpanMs);
    }

    [Fact]
    public void ZoomAt_WithSmallStartAndZoomOut_ClampsStartToZero()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        viewport.Pan(-400_000, 600_000);
        Assert.Equal(0, viewport.StartMs);
        Assert.Equal(MonitorFollowMode.Manual, viewport.Mode);

        viewport.ZoomAt(2.0, 1.0, 600_000);

        Assert.Equal(600_000, viewport.SpanMs);
        Assert.Equal(0, viewport.StartMs);
    }

    [Fact]
    public void Pan_ForwardToTheEnd_GoesLiveAtMaximum()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        viewport.Pan(-60_000, 600_000);
        Assert.Equal(MonitorFollowMode.Manual, viewport.Mode);

        viewport.Pan(1_000_000, 600_000);

        Assert.Equal(MonitorFollowMode.Live, viewport.Mode);
        Assert.Equal(330_000, viewport.StartMs);
    }

    [Fact]
    public void Update_InManualWithShorterDuration_ClampsStart()
    {
        var viewport = CreateLive(durationMs: 600_000, spanMs: 300_000);
        viewport.Pan(-60_000, 600_000);

        viewport.Update(300_000);

        Assert.Equal(MonitorFollowMode.Manual, viewport.Mode);
        Assert.Equal(150_000, viewport.StartMs);

        viewport.Update(100_000);

        Assert.Equal(0, viewport.StartMs);
    }

    [Fact]
    public void ZeroDuration_AllOperationsKeepAValidWindow()
    {
        var zoom = new InterviewMonitorViewport();
        zoom.ZoomAt(0.5, 0.0, 0);
        Assert.Equal(0, zoom.StartMs);
        Assert.InRange(zoom.SpanMs,
            InterviewMonitorViewport.MinSpanMs, InterviewMonitorViewport.SpanStepsMs[0]);

        var pan = new InterviewMonitorViewport();
        pan.Pan(-5_000, 0);
        Assert.Equal(0, pan.StartMs);
        Assert.InRange(pan.SpanMs,
            InterviewMonitorViewport.MinSpanMs, InterviewMonitorViewport.SpanStepsMs[0]);

        var live = new InterviewMonitorViewport();
        live.GoLive(0);
        Assert.Equal(0, live.StartMs);
        Assert.InRange(live.SpanMs,
            InterviewMonitorViewport.MinSpanMs, InterviewMonitorViewport.SpanStepsMs[0]);

        var whole = new InterviewMonitorViewport();
        whole.ShowWholeSession(0);
        Assert.Equal(0, whole.StartMs);
        Assert.InRange(whole.SpanMs,
            InterviewMonitorViewport.MinSpanMs, InterviewMonitorViewport.SpanStepsMs[0]);
    }

    [Fact]
    public void ZoomAt_ClampsAnchorFractionToVisibleWidth()
    {
        var viewport = new InterviewMonitorViewport();
        viewport.Update(600_000);

        viewport.ZoomAt(0.5, 5.0, 600_000);

        Assert.Equal(450_000, viewport.StartMs);
    }

    [Fact]
    public void Update_AtExactStepThresholds_PicksThatStepAndNextAtPlusOne()
    {
        for (int index = 0; index < InterviewMonitorViewport.SpanStepsMs.Count; index++)
        {
            long step = InterviewMonitorViewport.SpanStepsMs[index];
            long threshold = step * 9 / 10;
            long next = index + 1 < InterviewMonitorViewport.SpanStepsMs.Count
                ? InterviewMonitorViewport.SpanStepsMs[index + 1]
                : step * 2;

            var atThreshold = new InterviewMonitorViewport();
            atThreshold.Update(threshold);
            Assert.Equal(step, atThreshold.SpanMs);

            var pastThreshold = new InterviewMonitorViewport();
            pastThreshold.Update(threshold + 1);
            Assert.Equal(next, pastThreshold.SpanMs);
        }
    }

    private static InterviewMonitorViewport CreateLive(long durationMs, long spanMs)
    {
        var viewport = new InterviewMonitorViewport();
        viewport.Update(durationMs);
        viewport.ZoomAt((double)spanMs / viewport.SpanMs, 1.0, durationMs);
        viewport.Update(durationMs);
        Assert.Equal(MonitorFollowMode.Live, viewport.Mode);
        return viewport;
    }
}
