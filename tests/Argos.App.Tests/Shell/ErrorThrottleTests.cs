using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Limitador de avisos de error (tarea 15): un error repetido dentro de la ventana no vuelve a
/// abrir diálogo, y mientras hay uno abierto no se abre otro. El reloj se inyecta.
/// </summary>
public class ErrorThrottleTests
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    [Fact]
    public void FirstOccurrence_IsShown()
    {
        ErrorThrottle throttle = NewThrottle(out _);

        Assert.True(throttle.Decide("tipo|mensaje").Show);
    }

    [Fact]
    public void RepeatedWithinWindow_IsSuppressedWithoutReporting()
    {
        ErrorThrottle throttle = NewThrottle(out _);
        Assert.True(throttle.Decide("tipo|mensaje").Show);
        throttle.DialogClosed();

        ErrorThrottle.Decision first = throttle.Decide("tipo|mensaje");
        ErrorThrottle.Decision second = throttle.Decide("tipo|mensaje");

        Assert.False(first.Show);
        Assert.False(second.Show);
        Assert.Equal(0, first.Suppressed);
        Assert.Equal(0, second.Suppressed);
    }

    [Fact]
    public void RepeatedAfterWindow_ShowsAgainAndReportsTheBatch()
    {
        ErrorThrottle throttle = NewThrottle(out FakeClock clock);
        Assert.True(throttle.Decide("tipo|mensaje").Show);
        throttle.DialogClosed();
        throttle.Decide("tipo|mensaje");
        throttle.Decide("tipo|mensaje");

        clock.Advance(Window + TimeSpan.FromSeconds(1));

        ErrorThrottle.Decision shown = throttle.Decide("tipo|mensaje");

        Assert.True(shown.Show);
        Assert.Equal(2, shown.Suppressed);
    }

    [Fact]
    public void DifferentError_IsShown()
    {
        ErrorThrottle throttle = NewThrottle(out _);
        Assert.True(throttle.Decide("tipo|mensaje").Show);
        throttle.DialogClosed();

        Assert.True(throttle.Decide("otroTipo|otroMensaje").Show);
    }

    [Fact]
    public void WhileDialogOpen_IsSuppressed()
    {
        ErrorThrottle throttle = NewThrottle(out _);
        Assert.True(throttle.Decide("tipo|mensaje").Show);

        // Sigue abierto: ni el mismo error ni otro abren un segundo diálogo.
        Assert.False(throttle.Decide("tipo|mensaje").Show);
        Assert.False(throttle.Decide("otroTipo|otroMensaje").Show);

        Assert.Equal(2, throttle.DialogClosed());
    }

    [Fact]
    public void KeyFor_JoinsTypeAndMessage()
    {
        var exception = new InvalidOperationException("algo falló");

        Assert.Equal("System.InvalidOperationException|algo falló", ErrorThrottle.KeyFor(exception));
    }

    private static ErrorThrottle NewThrottle(out FakeClock clock)
    {
        var fake = new FakeClock();
        clock = fake;
        return new ErrorThrottle(Window, () => fake.Now);
    }

    /// <summary>Reloj controlado por la prueba.</summary>
    private sealed class FakeClock
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public DateTimeOffset Now => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
