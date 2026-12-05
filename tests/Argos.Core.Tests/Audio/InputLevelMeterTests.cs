using System;
using Argos.Core.Audio;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 120: medidor logarítmico, suavizado y aviso de silencio.</summary>
public class InputLevelMeterTests
{
    [Fact]
    public void Scale_IsLogarithmicFromMinus60ToZero()
    {
        Assert.Equal(0f, InputLevelMeter.Normalize(InputLevelMeter.ToDecibels(0)));
        Assert.Equal(0f, InputLevelMeter.Normalize(-60), 3);
        Assert.Equal(0.5f, InputLevelMeter.Normalize(-30), 3);
        Assert.Equal(1f, InputLevelMeter.Normalize(0), 3);
    }

    [Fact]
    public void Attack_IsFasterThanRelease()
    {
        var attack = new InputLevelMeter();
        attack.Update(0.5, TimeSpan.Zero);
        float first = attack.Level;
        attack.Update(0.5, TimeSpan.FromMilliseconds(33));
        float second = attack.Level;
        Assert.True(second > first);

        var release = new InputLevelMeter();
        release.Update(0.5, TimeSpan.Zero);
        float before = release.Level;
        release.Update(0, TimeSpan.FromMilliseconds(33));
        float after = release.Level;
        Assert.True(after < before);
        Assert.Equal(before * (1 - InputLevelMeter.Release), after, 3);
    }

    [Fact]
    public void Silence_IsReportedAfterFiveSecondsBelowThreshold()
    {
        var meter = new InputLevelMeter();
        for (int second = 0; second < 5; second++)
        {
            meter.Update(0.0001, TimeSpan.FromSeconds(second));
            Assert.False(meter.IsSilent, $"No debe avisar todavía a los {second} s.");
        }

        meter.Update(0.0001, TimeSpan.FromSeconds(5));
        Assert.True(meter.IsSilent);
    }

    [Fact]
    public void SoundAboveThreshold_ClearsTheSilenceWarning()
    {
        var meter = new InputLevelMeter();
        meter.Update(0, TimeSpan.Zero);
        meter.Update(0, TimeSpan.FromSeconds(5));
        Assert.True(meter.IsSilent);

        meter.Update(0.5, TimeSpan.FromSeconds(6));
        Assert.False(meter.IsSilent);
    }
}
