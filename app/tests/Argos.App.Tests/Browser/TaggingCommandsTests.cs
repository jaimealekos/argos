using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Xunit;

namespace Argos.App.Tests.Browser;

public class TaggingCommandsTests
{
    [Fact]
    public async Task SetRating_UpdatesCellsAndTogglesOffWhenRepeated()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1989.08.11 Playa/foto-1.jpg");
        tmp.WriteJpeg("1989.08.11 Playa/foto-2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter { FolderRelPath = "1989.08.11 Playa" });
        long[] ids = grid.Cells.Select(cell => cell.PhotoId).ToArray();

        TaggingCommands.SetRating(services, ids, 3);
        await grid.WaitForRefreshAsync();
        Assert.All(grid.Cells, cell => Assert.Equal(3, cell.Rating));

        TaggingCommands.SetRating(services, ids, 3);
        await grid.WaitForRefreshAsync();
        Assert.All(grid.Cells, cell => Assert.Equal(0, cell.Rating));
        services.CloseCollection();
    }

    [Fact]
    public async Task SetPickAndColor_UpdateCells()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var grid = new PhotoGridViewModel(services);
        await grid.ApplyAsync(new PhotoFilter());
        long id = grid.Cells.Single().PhotoId;

        TaggingCommands.SetPick(services, new[] { id }, Pick.Accepted);
        TaggingCommands.SetColor(services, new[] { id }, ColorLabel.Red);

        Assert.Equal(Pick.Accepted, grid.Cells.Single().Pick);
        Assert.Equal(ColorLabel.Red, grid.Cells.Single().Color);
        services.CloseCollection();
    }
}
