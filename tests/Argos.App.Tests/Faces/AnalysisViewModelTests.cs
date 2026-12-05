using Argos.App.Faces;
using Argos.App.Tests.Base;
using Argos.Core.Analysis;
using Xunit;

namespace Argos.App.Tests.Faces;

public class AnalysisViewModelTests
{
    [Fact]
    public async Task AnalysisWithFakeEngine_CompletesAndBoardHasGroups()
    {
        using var tmp = new TempCollection();
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f1.jpg");
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f2.jpg");
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f3.jpg");
        var (services, _) = await FacesTestSupport.OpenWithFakeEngineAsync(tmp);

        var analysis = new AnalysisViewModel(services);
        await analysis.StartCommand.ExecuteAsync(null);

        Assert.Equal(JobState.Completed, analysis.State);
        Assert.False(string.IsNullOrWhiteSpace(analysis.ProgressText));

        var board = new FaceBoardViewModel(services);
        await board.ReloadAsync();
        int groups = board.Suggestions.Count + board.Clusters.Count + (board.Loose is null ? 0 : 1);
        Assert.True(groups > 0, "la mesa debería tener al menos un grupo tras recargar");

        services.CloseCollection();
    }

    [Fact]
    public async Task PauseAndResume_ChangeTheState()
    {
        using var tmp = new TempCollection();
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f1.jpg");
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f2.jpg");
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/f3.jpg");
        (var services, _) = await FacesTestSupport.OpenWithFakeEngineAsync(tmp);

        var analysis = new AnalysisViewModel(services);
        Task start = analysis.StartCommand.ExecuteAsync(null);

        Assert.Equal(JobState.Running, analysis.State);

        analysis.PauseCommand.Execute(null);
        Assert.Equal(JobState.Paused, analysis.State);

        analysis.ResumeCommand.Execute(null);
        Assert.Equal(JobState.Running, analysis.State);

        analysis.CancelCommand.Execute(null);
        await start;

        services.CloseCollection();
    }

    [Fact]
    public async Task AnalysisWithMissingEngine_FailsWithMessage()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f1.jpg");
        (var services, _) = await FacesTestSupport.OpenWithMissingEngineAsync(tmp);

        var analysis = new AnalysisViewModel(services);
        await analysis.StartCommand.ExecuteAsync(null);

        Assert.Equal(JobState.Failed, analysis.State);
        Assert.True(analysis.HasError);
        Assert.False(string.IsNullOrWhiteSpace(analysis.ErrorMessage));

        services.CloseCollection();
    }

    [Fact]
    public async Task ReadOnly_StartReportsErrorAndStaysIdle()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f1.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenReadOnlyAsync(tmp);

        var analysis = new AnalysisViewModel(services);
        await analysis.StartCommand.ExecuteAsync(null);

        Assert.Equal(JobState.Idle, analysis.State);
        Assert.Contains(dialogs.Errors, error => error.Title == "No se puede analizar");

        services.CloseCollection();
    }

    [Fact]
    public async Task InterruptedAnalysis_ShowsResumeNotice()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/f1.jpg");
        (var services, var dialogs) = await FacesTestSupport.OpenAsync(tmp);
        services.Session!.Db.Catalog.SetSetting("faces.analysisIncomplete", "1");

        _ = new AnalysisViewModel(services);

        Assert.Contains(dialogs.ToastDetails, toast => toast.ActionText == "Continuar");

        services.CloseCollection();
    }
}
