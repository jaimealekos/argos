using System;
using Argos.Core.Audio;
using Xunit;

namespace Argos.Core.Tests.Audio;

public class VoicePlayerTests
{
    [Fact]
    public void NewPlayerIsIdle()
    {
        using var player = new VoicePlayer();

        Assert.False(player.IsPlaying);
        Assert.Equal(TimeSpan.Zero, player.Position);
        Assert.Equal(TimeSpan.Zero, player.Duration);
    }

    [Fact]
    public void PauseAndStopOnIdlePlayerDoNotThrow()
    {
        using var player = new VoicePlayer();

        player.Pause();
        player.Stop();

        Assert.False(player.IsPlaying);
    }
}
