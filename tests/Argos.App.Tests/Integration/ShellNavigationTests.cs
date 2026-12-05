using Argos.App.Shell;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Salto de pantalla desde otro módulo a través del <see cref="NavigationService"/>.</summary>
public class ShellNavigationTests
{
    [Fact]
    public async Task ToBrowser_ChangesScreenAndLeavesPendingFilter()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);
            shell.Current = Screen.People;

            services.Navigation.ToBrowser(new BrowserNavigation { Filter = new PhotoFilter { MinRating = 3 } });

            Assert.Equal(Screen.Browser, shell.Current);
            BrowserNavigation? pending = services.Navigation.TakePendingBrowser();
            Assert.NotNull(pending);
            Assert.Equal(3, pending!.Filter.MinRating);
            // Solo se consume una vez.
            Assert.Null(services.Navigation.TakePendingBrowser());
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ToFaces_WithoutOrganizeMode_DoesNotChangeScreen()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            services.UpdateSettings(s => s with { OrganizeMode = false });
            var shell = new ShellViewModel(services);
            Assert.Equal(Screen.Browser, shell.Current);

            services.Navigation.ToFaces(new FacesNavigation { PersonId = 7 });

            Assert.Equal(Screen.Browser, shell.Current);
            // La petición se descarta: no debe aplicarse si luego se activa el Modo organizar.
            Assert.Null(services.Navigation.TakePendingFaces());
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ToFaces_WithOrganizeMode_ChangesScreenAndKeepsPerson()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var shell = new ShellViewModel(services);

            services.Navigation.ToFaces(new FacesNavigation { PersonId = 7 });

            Assert.Equal(Screen.Faces, shell.Current);
            Assert.Equal(7, services.Navigation.TakePendingFaces()!.PersonId);
            services.CloseCollection();
        }
    }
}
