using System.IO;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Pantalla de carga de la apertura (tarea 145): el porcentaje reparte la barra según lo que tardó
/// cada paso la vez anterior, avanza dentro del paso sin llegar a su final antes de tiempo, nunca
/// retrocede y guarda los tiempos medidos al terminar. El reloj y el registro se inyectan.
/// </summary>
public sealed class OpeningProgressTests : IDisposable
{
    private const string Root = @"C:\fotos\pelicula";
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"argos-opening-{Guid.NewGuid():N}.json");
    private TimeSpan _now;

    public void Dispose()
    {
        if (File.Exists(_file))
            File.Delete(_file);
    }

    private OpeningProgress NewProgress() => new(new OpeningTimes(_file), () => _now, _ => { });

    [Fact]
    public void Begin_ShowsAtZeroWithStepsInOrder()
    {
        OpeningProgress progress = NewProgress();

        progress.Begin(Root, "Película", closesPrevious: false);

        Assert.True(progress.IsActive);
        Assert.Equal(0, progress.Percent);
        Assert.Equal("Película", progress.CollectionName);
        Assert.Equal(new[] { OpeningStep.Database, OpeningStep.Services, OpeningStep.Screens },
            progress.Steps.Select(item => item.Step));
    }

    [Fact]
    public void Begin_WithOpenCollection_AddsClosingStep()
    {
        OpeningProgress progress = NewProgress();

        progress.Begin(Root, "Película", closesPrevious: true);

        Assert.Equal(OpeningStep.Closing, progress.Steps[0].Step);
    }

    [Fact]
    public void StepThatTakesLonger_NeverReachesItsEnd()
    {
        OpeningProgress progress = NewProgress();
        progress.Begin(Root, "Película", closesPrevious: false);
        progress.Enter(OpeningStep.Database);

        _now += TimeSpan.FromMinutes(10);
        progress.Tick();

        double databaseShare = Share(OpeningStep.Database, includeClosing: false);
        Assert.InRange(progress.Fraction, databaseShare * 0.9, databaseShare * 0.98);
        Assert.Equal(OpeningStep.Database, progress.Steps.Single(item => item.IsCurrent).Step);
    }

    [Fact]
    public void Enter_MarksPreviousStepDoneAndJumpsToItsEnd()
    {
        OpeningProgress progress = NewProgress();
        progress.Begin(Root, "Película", closesPrevious: false);
        progress.Enter(OpeningStep.Database);
        _now += TimeSpan.FromMilliseconds(100);

        progress.Enter(OpeningStep.Services);

        Assert.True(progress.Steps[0].IsDone);
        Assert.True(progress.Steps[1].IsCurrent);
        Assert.Equal(Share(OpeningStep.Database, includeClosing: false), progress.Fraction, 3);
    }

    [Fact]
    public void Complete_SavesMeasuredTimes_AndNextOpeningUsesThem()
    {
        OpeningProgress first = NewProgress();
        first.Begin(Root, "Película", closesPrevious: false);
        first.Enter(OpeningStep.Database);
        _now += TimeSpan.FromSeconds(9);
        first.Enter(OpeningStep.Services);
        _now += TimeSpan.FromSeconds(1);
        first.Enter(OpeningStep.Screens);
        _now += TimeSpan.FromSeconds(0);
        first.Complete();

        Assert.False(first.IsActive);
        Assert.Equal(100, first.Percent);

        // La base tardó 9 de 10 s: en la apertura siguiente ocupa el 90 % de la barra.
        OpeningProgress second = NewProgress();
        second.Begin(Root, "Película", closesPrevious: false);
        second.Enter(OpeningStep.Database);
        second.Enter(OpeningStep.Services);
        Assert.Equal(0.9, second.Fraction, 2);
    }

    [Fact]
    public void Cancel_HidesWithoutSavingTimes()
    {
        OpeningProgress progress = NewProgress();
        progress.Begin(Root, "Película", closesPrevious: false);
        progress.Enter(OpeningStep.Database);
        _now += TimeSpan.FromSeconds(30);

        progress.Cancel();

        Assert.False(progress.IsActive);
        Assert.Null(new OpeningTimes(_file).Get(Root, OpeningStep.Database));
    }

    [Fact]
    public void AddFirstScan_DoesNotMoveTheBarBackwards()
    {
        OpeningProgress progress = NewProgress();
        progress.Begin(Root, "Película", closesPrevious: false);
        progress.Enter(OpeningStep.Database);
        progress.Enter(OpeningStep.Services);
        progress.Enter(OpeningStep.Screens);
        double before = progress.Fraction;

        progress.AddFirstScan();
        progress.Enter(OpeningStep.FirstScan);

        Assert.True(progress.Fraction >= before);
        Assert.Equal(OpeningStep.FirstScan, progress.Steps[^1].Step);
    }

    [Fact]
    public void UnreadableTimesFile_FallsBackToDefaults()
    {
        File.WriteAllText(_file, "{ esto no es json");
        OpeningProgress progress = NewProgress();

        progress.Begin(Root, "Película", closesPrevious: false);
        progress.Enter(OpeningStep.Database);
        progress.Enter(OpeningStep.Services);

        Assert.Equal(Share(OpeningStep.Database, includeClosing: false), progress.Fraction, 3);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 0.425)]
    [InlineData(1, 0.85)]
    public void WithinStep_IsLinearUpToTheExpectedTime(double ratio, double expected)
    {
        double inside = OpeningProgress.WithinStep(TimeSpan.FromSeconds(4 * ratio), TimeSpan.FromSeconds(4));

        Assert.Equal(expected, inside, 3);
    }

    private static double Share(OpeningStep step, bool includeClosing)
    {
        var steps = new List<OpeningStep> { OpeningStep.Database, OpeningStep.Services, OpeningStep.Screens };
        if (includeClosing)
            steps.Add(OpeningStep.Closing);
        double total = steps.Sum(s => OpeningProgress.DefaultDurations[s].TotalMilliseconds);
        return OpeningProgress.DefaultDurations[step].TotalMilliseconds / total;
    }
}
