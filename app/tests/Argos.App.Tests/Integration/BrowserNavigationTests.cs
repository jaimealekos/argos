using System.IO;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Engine;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Saltos del navegador: abrir el visor con la selección y el panel de análisis de una carpeta.</summary>
public class BrowserNavigationTests
{
    [Fact]
    public async Task ViewerRequested_OpensViewerWithTheSelectedPhoto()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg", "A/2.jpg");
        using (temp)
        {
            var browser = new BrowserViewModel(services);
            NavigationWiring.Attach(browser, services.Navigation);
            await browser.ApplyCurrentAsync();

            PhotoCell first = browser.Grid.Cells[0];
            browser.Grid.SelectSingle(first);

            ViewerNavigation? viewer = null;
            services.Navigation.ViewerRequested += (_, request) => viewer = request;
            browser.Grid.OpenViewerCommand.Execute(null);

            Assert.NotNull(viewer);
            Assert.Equal(first.PhotoId, viewer!.PhotoIds[viewer.StartIndex]);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task AnalyzeRequested_OpensFacesWithTheFolderScope()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("1989.08.11 Playa/1.jpg");
        using (temp)
        {
            var browser = new BrowserViewModel(services);
            NavigationWiring.Attach(browser, services.Navigation);
            FolderNode folder = browser.Tree.Root.Children.Single(node => node.RelPath.EndsWith("Playa"));

            browser.Tree.AnalyzeCommand.Execute(folder);

            FacesNavigation? faces = services.Navigation.TakePendingFaces();
            Assert.NotNull(faces);
            Assert.True(faces!.OpenAnalysis);
            Assert.Equal(folder.RelPath, faces.AnalysisScope);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ContentSearch_ComesFromSharedAppServices()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        // Sin «IndexedCountHook», la única vía del navegador para buscar por contenido es
        // AppServices.SharedContentSearch. Se apunta el motor a un ejecutable inexistente para que
        // esa ruta falle de forma determinista, sin lanzar ningún proceso ni usar la red.
        string missingEngine = Path.Combine(Path.GetTempPath(),
            "argos-engine-inexistente-" + Guid.NewGuid().ToString("N") + ".exe");
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs,
            _ => new EngineClient(new EngineOptions(missingEngine, tmp.Root, Fake: true)));
        await services.OpenCollectionAsync(tmp.Root);

        var browser = new BrowserViewModel(services);
        Assert.NotNull(services.SharedContentSearch);
        browser.Filter.Accept(new SearchSuggestion("content",
            "Buscar «playa» en lo que sale en las fotos", null, "playa"));

        await browser.ApplyCurrentAsync();

        Assert.Contains(browser.Filter.Chips,
            chip => chip.Key == "content" && chip.Text.Contains("no disponible"));
        Assert.Contains(dialogs.Toasts, toast => toast.Contains("contenido"));
        browser.Dispose();
        services.CloseCollection();
    }
}
