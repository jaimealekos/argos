using System;
using Argos.Core.Audio;
using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: sesiones de entrevista deducidas por huecos entre notas.</summary>
public class AudioNoteSessionsTests
{
    [Fact]
    public void NotesCloserThanTheGapShareTheSessionOfTheFirst()
    {
        var recordings = new[]
        {
            Note(1, createdUtc: 1000, durationMs: 60_000),
            Note(2, createdUtc: 1300, durationMs: 60_000),
            Note(3, createdUtc: 1600, durationMs: 10_000),
        };

        var sessions = AudioNoteSessions.Derive(recordings, AudioNoteSessions.DefaultGap);

        Assert.Equal(1000, sessions[1]);
        Assert.Equal(1000, sessions[2]);
        Assert.Equal(1000, sessions[3]);
    }

    [Fact]
    public void AGapOfTenMinutesOrMoreStartsANewSession()
    {
        var recordings = new[]
        {
            Note(1, createdUtc: 1000, durationMs: 60_000),
            Note(2, createdUtc: 1660, durationMs: 10_000),
        };

        var sessions = AudioNoteSessions.Derive(recordings, AudioNoteSessions.DefaultGap);

        Assert.Equal(1000, sessions[1]);
        Assert.Equal(1660, sessions[2]);
    }

    [Fact]
    public void ExplicitSessionIdWinsAndTheFollowingNotesContinueIt()
    {
        var recordings = new[]
        {
            Note(1, createdUtc: 1000, durationMs: 60_000),
            Note(2, createdUtc: 5000, durationMs: 30_000, sessionId: 42),
            Note(3, createdUtc: 5010, durationMs: 30_000),
        };

        var sessions = AudioNoteSessions.Derive(recordings, AudioNoteSessions.DefaultGap);

        Assert.Equal(1000, sessions[1]);
        Assert.Equal(42, sessions[2]);
        Assert.Equal(42, sessions[3]);
    }

    [Fact]
    public void NegativeGapStillCountsAsTheSameSession()
    {
        var recordings = new[]
        {
            Note(1, createdUtc: 1000, durationMs: 120_000),
            Note(2, createdUtc: 1050, durationMs: 10_000),
        };

        var sessions = AudioNoteSessions.Derive(recordings, AudioNoteSessions.DefaultGap);

        Assert.Equal(1000, sessions[2]);
    }

    [Fact]
    public void ZeroGapIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioNoteSessions.Derive(Array.Empty<Recording>(), TimeSpan.Zero));
    }

    private static Recording Note(long id, long createdUtc, int durationMs, long? sessionId = null)
        => new(id, 1, id + ".mp3", durationMs, createdUtc, SessionId: sessionId);
}
