using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.People;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Saltos de Personas y su ficha hacia Carpetas (chip de persona) y Caras.</summary>
public class PeopleNavigationTests
{
    [Fact]
    public async Task ShowPhotos_LeavesBrowserWithThePersonChip()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            long personId = services.Session!.Db.Catalog.CreatePerson("Ana");
            var people = new PeopleViewModel(services);
            NavigationWiring.Attach(people, services.Navigation);

            PersonCard card = people.People.Single(c => c.PersonId == personId);
            people.ShowPhotosCommand.Execute(card);

            BrowserNavigation? browser = services.Navigation.TakePendingBrowser();
            Assert.NotNull(browser);
            Assert.Equal(new[] { personId }, browser!.Filter.PersonIds);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task ReviewFaces_LeavesFacesWithoutPersonForUnnamed()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var people = new PeopleViewModel(services);
            NavigationWiring.Attach(people, services.Navigation);

            people.ReviewFacesCommand.Execute(null);

            FacesNavigation? faces = services.Navigation.TakePendingFaces();
            Assert.NotNull(faces);
            Assert.Null(faces!.PersonId);
            services.CloseCollection();
        }
    }

    [Fact]
    public async Task Detail_OpensTheViewerWithTheGridSequence()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            long ana = services.Session!.Db.Catalog.CreatePerson("Ana");
            long photo = services.Session.Db.Catalog.GetPhotoByPath("A/1.jpg")!.Id;
            PeopleTestSupport.AddFace(services.Session.Db.Catalog, photo, ana);
            var detail = new PersonDetailViewModel(services, ana);
            NavigationWiring.Attach(detail, services.Navigation);
            await detail.ReloadAsync();
            ViewerNavigation? request = null;
            services.Navigation.ViewerRequested += (_, value) => request = value;

            if (detail.Grid.Cells.Count > 0)
            {
                detail.Grid.SelectSingle(detail.Grid.Cells[0]);
                detail.Grid.OpenViewerCommand.Execute(null);
            }

            Assert.NotNull(request);
            Assert.Equal(0, request!.StartIndex);
            services.CloseCollection();
        }
    }
}
