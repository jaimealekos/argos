using Argos.App.Memory;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Integration;

/// <summary>Saltos de los diálogos de memoria (duplicados).</summary>
public class MemoryNavigationTests
{
    [Fact]
    public async Task DuplicatesShowInFolder_LeavesBrowserInThatFolder()
    {
        var (temp, services) = await NavigationTestSupport.OpenAsync("A/1.jpg");
        using (temp)
        {
            var duplicates = new DuplicatesViewModel(services);
            NavigationWiring.Attach(duplicates, services.Navigation);

            duplicates.ShowInFolderCommand.Execute(
                new DuplicatePhoto(1, "A/1.jpg", "10 KB", "40×30", 0, 0));

            BrowserNavigation? browser = services.Navigation.TakePendingBrowser();
            Assert.NotNull(browser);
            Assert.Equal("A", browser!.Filter.FolderRelPath);
            Assert.False(browser.Filter.IncludeSubfolders);
            Assert.Equal(1, browser.SelectPhotoId);
            services.CloseCollection();
        }
    }
}
