using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// El letrero va arriba de la columna izquierda y la barra superior cabe siempre: con
/// poco ancho la impresión pasa a «Más acciones» y las pestañas se quedan en iconos.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class TopBarVisualTests
{
    private readonly VisualTestHost _host;

    public TopBarVisualTests(VisualTestHost host) => _host = host;

    [Theory]
    [InlineData(1920, 1000, true)]
    [InlineData(1440, 900, true)]
    [InlineData(1000, 700, false)]
    [InlineData(760, 560, false)]
    public Task TopBar_FitsAndBrandSitsOnTheLeftColumn(double width, double height, bool labels) =>
        WithWindowAsync(width, height, (_, _, root) =>
        {
            AssertTopBar(root, labels);
            AssertBrandIn(root, "LeftPanel");

            // Plegada, la columna izquierda no deja un hueco vacío.
            FrameworkElement leftPanel = Named(root, "LeftPanel");
            if (leftPanel.Visibility != Visibility.Visible)
                Assert.Equal(0, ((Grid)leftPanel.Parent).ColumnDefinitions[0].ActualWidth);
        });

    [Fact]
    public Task TopBar_KeepsFittingAfterChangingScreenAndWidth() =>
        WithWindowAsync(1000, 700, (window, shell, root) =>
        {
            AssertTopBar(root, labels: false);

            Go(shell, window, Screen.Timeline);
            AssertTopBar(root, labels: false);
            AssertBrandIn(root, "LeftPanel");

            Go(shell, window, Screen.People);
            AssertTopBar(root, labels: false);
            Assert.Empty(Descendants<BrandBox>(root));

            Go(shell, window, Screen.Browser);
            AssertBrandIn(root, "LeftPanel");

            Resize(window, 1600);
            AssertTopBar(root, labels: true);
            Resize(window, 1000);
            AssertTopBar(root, labels: false);

            Go(shell, window, Screen.Home);
            AssertBrandIn(root, "HomeBrandSlot");
        });

    private async Task WithWindowAsync(
        double width, double height, Action<Window, ShellViewModel, FrameworkElement> check)
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        Argos.App.Browser.BrowserModule.Register();
        Argos.App.People.PeopleModule.Register();
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        try
        {
            _host.Run(() =>
            {
                var shell = new ShellViewModel(services);
                // El contenido se aloja en otra ventana: MainWindow se recolocaría dentro de la pantalla.
                // MainWindow no se cierra: sin haberse mostrado no tiene medidas y no podría guardarlas.
                var main = new MainWindow(services, shell);
                var root = (FrameworkElement)main.Content;
                main.Content = null;
                var window = new Window
                {
                    Content = root, DataContext = shell, Width = width, Height = height,
                    Left = -20_000, Top = -20_000, ShowInTaskbar = false, ShowActivated = false,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                };
                window.Show();
                Go(shell, window, Screen.Browser);
                check(window, shell, root);
                window.Content = null;
                window.Close();
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }
    }

    private void Go(ShellViewModel shell, Window window, Screen screen)
    {
        shell.Current = screen;
        Settle(window);
    }

    private void Resize(Window window, double width)
    {
        window.Width = width;
        Settle(window);
    }

    private void Settle(Window window)
    {
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static void AssertTopBar(FrameworkElement root, bool labels)
    {
        FrameworkElement tabs = Named(root, "Tabs");
        Assert.Equal(labels, tabs.Tag is null);

        FrameworkElement actions = Named(root, "Actions");
        FrameworkElement search = Named(root, "SearchBox");
        double tabsRight = Right(tabs, root);
        double searchLeft = search.TranslatePoint(new Point(0, 0), root).X;
        double actionsLeft = actions.TranslatePoint(new Point(0, 0), root).X;
        double actionsRight = Right(actions, root);
        Assert.True(tabsRight <= searchLeft, $"Las pestañas ({tabsRight}) pisan el buscador ({searchLeft}).");
        Assert.Equal(actionsLeft, Right(search, root) + search.Margin.Right, 1.0);
        Assert.True(actionsRight <= root.ActualWidth, $"Las acciones acaban en {actionsRight} de {root.ActualWidth}.");
    }

    private static void AssertBrandIn(FrameworkElement root, string hostName)
    {
        BrandBox brand = Assert.Single(Descendants<BrandBox>(root));
        Assert.Contains(Descendants<FrameworkElement>(root).Where(e => e.Name == hostName),
            host => Descendants<BrandBox>(host).Contains(brand));
    }

    private static double Right(FrameworkElement element, FrameworkElement root) =>
        element.TranslatePoint(new Point(element.ActualWidth, 0), root).X;

    private static FrameworkElement Named(DependencyObject root, string name) =>
        Descendants<FrameworkElement>(root).First(e => e.Name == name);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (T nested in Descendants<T>(child))
                yield return nested;
        }
    }
}
