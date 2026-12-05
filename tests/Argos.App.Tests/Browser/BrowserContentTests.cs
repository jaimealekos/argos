using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Engine;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Búsqueda por contenido en la pantalla Principal: estado vacío sin vectores y botón
/// «Analizar contenido» (docs/modulos/app-navegador.md, comportamiento 3).
/// </summary>
public class BrowserContentTests
{
    private static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenAsync(TempCollection tmp)
    {
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    private static SearchSuggestion ContentSuggestion(string query) =>
        new("content", $"Buscar «{query}» en lo que sale en las fotos", null, query);

    [Fact]
    public async Task ContentWithoutIndex_ShowsAnalyzeEmptyState()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var (services, _) = await OpenAsync(tmp);

        var browser = new BrowserViewModel(services) { IndexedCountHook = () => Task.FromResult(0) };
        browser.Filter.Accept(ContentSuggestion("playa"));

        Assert.True(browser.ContentIndexEmpty);
        Assert.True(browser.Grid.IsEmpty);
        Assert.Contains("analizado", browser.Grid.EmptyTitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task AnalyzeContentCommand_RequestsAnalysisForTheWholeCollection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var (services, _) = await OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        FolderNode? requested = null;
        browser.AnalyzeRequested += (_, node) => requested = node;

        browser.AnalyzeContentCommand.Execute(null);

        Assert.Same(browser.Tree.Root, requested);
        services.CloseCollection();
    }

    [Fact]
    public async Task ContentWithoutEngine_FlagsChipAndToasts()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var (services, dialogs) = await OpenAsync(tmp);

        var browser = new BrowserViewModel(services)
        {
            IndexedCountHook = () => throw new EngineUnavailableException("sin motor"),
        };
        browser.Filter.Accept(ContentSuggestion("playa"));

        Assert.Contains(browser.Filter.Chips, chip => chip.Key == "content" && chip.Text.Contains("no disponible"));
        Assert.Contains(dialogs.Toasts, toast => toast.Contains("contenido"));
        services.CloseCollection();
    }
}
