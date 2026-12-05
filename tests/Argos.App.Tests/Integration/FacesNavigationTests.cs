using Argos.App.Faces;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Salto de la mesa de caras hacia el visor con la cara resaltada.</summary>
public class FacesNavigationTests
{
    [Fact]
    public async Task OpenPhoto_LeavesViewerWithTheHighlightedFace()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var board = new FaceBoardViewModel(services);
            NavigationWiring.Attach(board, services.Navigation);

            ViewerNavigation? viewer = null;
            services.Navigation.ViewerRequested += (_, request) => viewer = request;

            board.OpenPhotoCommand.Execute(new BoardFaceItem(7, 42, null));

            Assert.NotNull(viewer);
            Assert.Equal(new long[] { 42 }, viewer!.PhotoIds);
            Assert.Equal(7, viewer.HighlightFaceId);
            services.CloseCollection();
        }
    }
}
