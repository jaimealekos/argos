using System.Windows;
using System.Windows.Controls;
using Argos.App.Browser;
using Argos.App.Faces;
using Argos.App.Shell;
using Argos.App.Timeline;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

public class ScreenHostTests
{
    [Fact]
    public void Show_CreatesEachScreenOnceAndReusesItWhenReturning()
    {
        int created = 0;
        ScreenHost? host = null;

        StaPump.Run(_ =>
        {
            host = new ScreenHost(_ =>
            {
                created++;
                return new Border();
            });

            host.Show(Screen.Browser);
            host.Show(Screen.People);
            host.Show(Screen.Browser);
        }, TimeSpan.FromSeconds(30));

        Assert.NotNull(host);
        Assert.Equal(2, created);
        Assert.Equal(2, host!.CreatedCount);
    }

    [Fact]
    public void Show_ReusedScreen_NotifiesActivationOnlyWhenReturning()
    {
        var activations = new List<Screen>();
        ScreenHost? host = null;

        StaPump.Run(_ =>
        {
            host = new ScreenHost(screen => new ActivationProbe(screen, activations));
            host.Show(Screen.Browser);   // primera vez: la carga su Loaded, no OnActivated
            host.Show(Screen.People);
            host.Show(Screen.Browser);   // reutilizada: se avisa
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { Screen.Browser }, activations);
    }

    [Fact]
    public void Show_SameScreenAgain_StillNotifiesActivation()
    {
        var activations = new List<Screen>();
        ScreenHost? host = null;

        StaPump.Run(_ =>
        {
            host = new ScreenHost(screen => new ActivationProbe(screen, activations));
            host.Show(Screen.Browser);
            host.Show(Screen.Browser);   // sigue siendo Carpetas, pero puede traer petición nueva
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { Screen.Browser }, activations);
    }

    [Fact]
    public void Reset_DiscardsViewsSoTheyAreRecreatedForNextCollection()
    {
        int created = 0;
        ScreenHost? host = null;

        StaPump.Run(_ =>
        {
            host = new ScreenHost(_ =>
            {
                created++;
                return new Border();
            });
            host.Show(Screen.Browser);
            host.Reset();
            host.Show(Screen.Browser);
        }, TimeSpan.FromSeconds(30));

        Assert.Equal(2, created);
    }

    [Fact]
    public void Activation_ConsumesPendingNavigation_AndReloadsOnlyWhenCatalogChanged()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        ScreenHost? host = null;
        NavigationAwareProbe? probe = null;

        StaPump.Run(_ =>
        {
            probe = new NavigationAwareProbe(services);
            NavigationAwareProbe local = probe;
            host = new ScreenHost(screen => screen == Screen.Browser ? local : new Border());
            host.Show(Screen.Browser);
            probe.MarkLoaded();

            // Petición pendiente para Carpetas estando ya en Carpetas: se consume.
            services.Navigation.ToBrowser(new BrowserNavigation
            {
                Filter = new PhotoFilter { FolderRelPath = "1989.08.11 Playa" },
            });
            host.Show(Screen.Browser);
            Assert.Equal("1989.08.11 Playa", local.LastFolder);

            // El catálogo cambia mientras está oculta: al volver recarga.
            host.Show(Screen.People);
            services.RaiseFacesChanged();
            host.Show(Screen.Browser);
            Assert.Equal(1, local.Reloads);

            // Sin cambios: no recarga.
            host.Show(Screen.People);
            host.Show(Screen.Browser);
            Assert.Equal(1, local.Reloads);
        }, TimeSpan.FromSeconds(30));

        Assert.NotNull(host);
        Assert.NotNull(probe);
    }

    [Theory]
    [InlineData(typeof(BrowserView))]
    [InlineData(typeof(FacesView))]
    [InlineData(typeof(TimelineView))]
    public void ScreenViews_ImplementActivationContract(Type type) =>
        Assert.Contains(typeof(IScreenActivation), type.GetInterfaces());

    private sealed class ActivationProbe : Border, IScreenActivation
    {
        private readonly Screen _screen;
        private readonly List<Screen> _activations;

        public ActivationProbe(Screen screen, List<Screen> activations)
        {
            _screen = screen;
            _activations = activations;
        }

        public void OnActivated() => _activations.Add(_screen);
    }

    /// <summary>
    /// Sonda que reproduce el contrato que cumplen las vistas reales al reactivarse: consume la
    /// petición pendiente de su pantalla y recarga solo si cambió la versión del catálogo.
    /// </summary>
    private sealed class NavigationAwareProbe : Border, IScreenActivation
    {
        private readonly AppServices _services;
        private long _loadedVersion = -1;

        public NavigationAwareProbe(AppServices services) => _services = services;

        public string? LastFolder { get; private set; }

        public int Reloads { get; private set; }

        public void MarkLoaded() => _loadedVersion = _services.CatalogVersion;

        public void OnActivated()
        {
            if (_services.Navigation.TakePendingBrowser() is { } request)
                LastFolder = request.Filter.FolderRelPath;

            if (_services.CatalogVersion != _loadedVersion)
            {
                Reloads++;
                _loadedVersion = _services.CatalogVersion;
            }
        }
    }
}
