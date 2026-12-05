using Argos.App.Browser;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.App.Tests.People;
using Argos.App.Timeline;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>
/// Historial en el <see cref="ShellViewModel"/> (tarea 27): cambiar de pantalla y volver restaura,
/// ir Atrás no apila ni corta la rama de Adelante, y cada pantalla captura y restaura su estado.
/// </summary>
public class ShellHistoryTests
{
    [Fact]
    public async Task NavigateAway_ThenGoBack_RestoresScreen()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);
            Assert.Equal(Screen.Browser, shell.Current);
            Assert.False(shell.CanGoBack);

            shell.NavigateCommand.Execute(Screen.People);
            Assert.Equal(Screen.People, shell.Current);
            Assert.True(shell.CanGoBack);

            shell.GoBackCommand.Execute(null);

            Assert.Equal(Screen.Browser, shell.Current);
            Assert.True(shell.CanGoForward);

            shell.GoForwardCommand.Execute(null);

            Assert.Equal(Screen.People, shell.Current);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task GoBack_DoesNotPushNorCutForwardBranch()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);
            // La fuente captura un estado distinto del que se apiló: si Atrás apilara, se notaría.
            var source = new FakeSource(Screen.Browser);
            shell.RegisterSource(Screen.Browser, source);
            shell.NavigateCommand.Execute(Screen.People);
            Assert.Equal(2, shell.History.Count);

            shell.GoBackCommand.Execute(null);

            Assert.Equal(Screen.Browser, shell.Current);
            Assert.Equal(2, shell.History.Count);
            Assert.True(shell.CanGoForward);

            // La rama de Adelante sigue viva: se puede volver a Personas.
            shell.GoForwardCommand.Execute(null);
            Assert.Equal(Screen.People, shell.Current);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task RegisterSource_OnGoBack_RestoresCapturedState()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);
            var source = new FakeSource(Screen.Browser);
            shell.RegisterSource(Screen.Browser, source);

            // La pantalla navega dentro de sí misma: se apila su estado capturado.
            source.RaiseNavigation();
            shell.NavigateCommand.Execute(Screen.People);

            shell.GoBackCommand.Execute(null);

            Assert.Equal(Screen.Browser, shell.Current);
            Assert.NotNull(source.LastRestored);
            Assert.Equal(Screen.Browser, source.LastRestored!.Screen);
            Assert.Equal(1990, source.LastRestored.Year);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task SourceNavigationChanged_PushesStep()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);
            var source = new FakeSource(Screen.Browser);
            shell.RegisterSource(Screen.Browser, source);
            int before = shell.History.Count;

            source.RaiseNavigation();

            Assert.Equal(before + 1, shell.History.Count);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Browser_RoundTrip_RestoresFilterPhotoAndTree()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1989.08.11 Playa" }, includeSubfolders: true);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        browser.Grid.SelectSingle(browser.Grid.Cells[1]);
        long selected = browser.Grid.Current!.PhotoId;

        NavigationState captured = browser.Capture();
        Assert.Equal("1989.08.11 Playa", captured.Filter!.FolderRelPath);
        Assert.Equal(selected, captured.PhotoId);

        // Cambia de carpeta y restaura: vuelven el filtro, la foto seleccionada y la fila del árbol.
        browser.Filter.SetFolders(new[] { "1992.02.00 Nieve" }, includeSubfolders: true);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        browser.Restore(captured);
        await browser.ApplyCurrentAsync();

        Assert.Equal("1989.08.11 Playa", browser.Filter.Filter.FolderRelPath);
        Assert.Equal(selected, browser.Grid.Current!.PhotoId);
        Assert.Equal("1989.08.11 Playa", browser.Tree.Selected!.RelPath);
        services.CloseCollection();
    }

    [Fact]
    public async Task People_RoundTrip_RestoresOpenCard()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var people = new PeopleViewModel(services);
            people.SetOpenPerson(7);
            NavigationState captured = people.Capture();
            Assert.Equal(7, captured.PersonId);

            people.SetOpenPerson(null);
            long? reopened = null;
            bool collapsed = false;
            people.OpenRequested += (_, id) => reopened = id;
            people.CollapseRequested += (_, _) => collapsed = true;

            people.Restore(captured);
            Assert.Equal(7, reopened);
            Assert.False(collapsed);

            people.Restore(new NavigationState { Screen = Screen.People, PersonId = null });
            Assert.True(collapsed);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Timeline_RoundTrip_RestoresYear()
    {
        using var tmp = new TempCollection();
        PeopleTestSupport.WriteTimelineCollection(tmp);
        AppServices services = await PeopleTestSupport.OpenAsync(tmp);

        var timeline = new TimelineViewModel(services);
        await timeline.SelectYearAsync(1979);
        NavigationState captured = timeline.Capture();
        Assert.Equal(1979, captured.Year);

        await timeline.SelectYearAsync(1988);
        timeline.Restore(captured);
        await timeline.WaitForPeriodAsync();

        Assert.Equal(1979, timeline.SelectedYear);
        Assert.Null(timeline.Filter.Filter.YearFrom);
        Assert.Null(timeline.Filter.Filter.YearTo);
        services.CloseCollection();
    }

    /// <summary>Fuente de estado de prueba que no depende de ninguna vista.</summary>
    private sealed class FakeSource : INavigationStateSource
    {
        public FakeSource(Screen screen) => Screen = screen;

        public Screen Screen { get; }

        public NavigationState? LastRestored { get; private set; }

        public event EventHandler? NavigationChanged;

        public NavigationState Capture() => new() { Screen = Screen, Year = 1990 };

        public void Restore(NavigationState state) => LastRestored = state;

        public void RaiseNavigation() => NavigationChanged?.Invoke(this, EventArgs.Empty);
    }
}
