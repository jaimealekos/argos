using Argos.App.Browser;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

public class FolderTreeViewModelTests
{
    [Fact]
    public async Task Reload_BuildsTreeWithDatesNamesAndRecursiveCounts()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);

        FolderNode playa = tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa");
        Assert.Equal("11 ago 1989", playa.DateText);
        Assert.Equal("Playa", playa.DisplayName);
        Assert.Equal(3, playa.PhotoCount);

        FolderNode nieve = tree.Root.Children.Single(node => node.Name == "1992.02.00 Nieve");
        Assert.Equal("feb 1992", nieve.DateText);
        Assert.Equal("Nieve", nieve.DisplayName);
        Assert.Equal(2, nieve.PhotoCount);

        FolderNode caja = tree.Root.Children.Single(node => node.Name == "Caja 2");
        Assert.Null(caja.DateText);
        Assert.Equal("Caja 2", caja.DisplayName);
        Assert.Equal(2, caja.PhotoCount);

        Assert.Equal(7, tree.Root.PhotoCount);
        services.CloseCollection();
    }

    /// <summary>Tarea 109: una carpeta ignorada sale del árbol y vuelve al dejar de ignorarla.</summary>
    [Fact]
    public async Task Reload_HidesIgnoredFoldersAndShowsThemAgainWhenUnignored()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        services.TryWithDatabase(session => session.Db.Catalog.SetSetting("ignored_folder_names", "Caja 2"));
        tree.Reload();
        Assert.DoesNotContain(tree.Root.Children, node => node.Name == "Caja 2");
        Assert.Equal(5, tree.Root.PhotoCount);

        services.TryWithDatabase(session => session.Db.Catalog.SetSetting("ignored_folder_names", string.Empty));
        tree.Reload();
        Assert.Contains(tree.Root.Children, node => node.Name == "Caja 2");
        Assert.Equal(7, tree.Root.PhotoCount);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_KeepsSelectionByRelativePath()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode caja = tree.Root.Children.Single(node => node.Name == "Caja 2");
        FolderNode child = caja.Children.Single();
        tree.Selected = child;

        tree.Reload();

        Assert.NotNull(tree.Selected);
        Assert.Equal("Caja 2/ROL-010", tree.Selected!.RelPath);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_PersistsExpansionAndDoesNotReannounceSameSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode caja = tree.Root.Children.Single(node => node.Name == "Caja 2");
        FolderNode child = caja.Children.Single();
        caja.IsExpanded = true;

        int announced = 0;
        tree.SelectedChanged += (_, _) => announced++;
        tree.Selected = child;
        Assert.Equal(1, announced);

        tree.Reload();

        FolderNode reloaded = tree.Root.Children.Single(node => node.Name == "Caja 2");
        Assert.True(reloaded.IsExpanded);
        Assert.Equal("Caja 2/ROL-010", tree.Selected!.RelPath);
        Assert.Equal(1, announced);          // la misma ruta no vuelve a avisar
        services.CloseCollection();
    }

    [Fact]
    public async Task NewTree_SelectsTheWholeCollectionRow()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);

        Assert.Same(tree.Root, tree.Selected);
        Assert.True(tree.Root.IsSelected);
        Assert.DoesNotContain(Marked(tree), node => !node.IsRoot);
        services.CloseCollection();
    }

    [Fact]
    public async Task SelectingFolderRootFolder_LeavesExactlyOneRowMarked()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode playa = tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa");

        tree.Selected = playa;
        Assert.Equal(new[] { playa }, Marked(tree).ToArray());

        tree.Selected = tree.Root;
        Assert.Equal(new[] { tree.Root }, Marked(tree).ToArray());

        tree.Selected = playa;
        Assert.Equal(new[] { playa }, Marked(tree).ToArray());
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_KeepsTheMarkedRow()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode caja = tree.Root.Children.Single(node => node.Name == "Caja 2");
        tree.Selected = caja.Children.Single();

        tree.Reload();

        FolderNode reloaded = tree.Root.Children.Single(node => node.Name == "Caja 2").Children.Single();
        Assert.True(reloaded.IsSelected);
        Assert.Equal(new[] { reloaded }, Marked(tree).ToArray());
        services.CloseCollection();
    }

    [Fact]
    public async Task NewTree_SetsRowLevels()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);

        Assert.Equal(0, tree.Root.Level);
        Assert.Equal(1, tree.Root.Children.Single(node => node.Name == "Caja 2").Level);
        Assert.Equal(2, tree.Root.Children.Single(node => node.Name == "Caja 2").Children.Single().Level);
        services.CloseCollection();
    }

    [Fact]
    public async Task Root_CannotBeCollapsed()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);

        tree.Root.IsExpanded = false;
        Assert.True(tree.Root.IsExpanded);
        services.CloseCollection();
    }

    [Fact]
    public async Task Reload_WhenSelectedFolderDisappears_FallsBackToRoot()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        long folderId = services.Session!.Db.Catalog.EnsureFolder("Suelta");
        tree.Reload();
        tree.Selected = tree.Root.Children.Single(node => node.Name == "Suelta");

        services.Session.Db.Catalog.DeleteFolderIfEmpty(folderId);
        tree.Reload();

        Assert.Same(tree.Root, tree.Selected);
        Assert.True(tree.Root.IsSelected);
        Assert.DoesNotContain(Marked(tree), node => !node.IsRoot);
        services.CloseCollection();
    }

    [Fact]
    public async Task Counter_ShowsThousandsSeparatorWithoutTheWord()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var tree = new FolderTreeViewModel(services);
        FolderNode playa = tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa");

        Assert.Equal("3", playa.CountNumber);

        playa.PhotoCount = 1204;
        Assert.Equal("1.204", playa.CountNumber);
        services.CloseCollection();
    }

    [Fact]
    public async Task RowToolTipAndAccessibleName_IncludeTheNote()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        long folderId = services.Session!.Db.Catalog.GetFolder("1989.08.11 Playa")!.Id;
        services.Session.Db.Catalog.SetFolderNote(folderId, "verano");

        var tree = new FolderTreeViewModel(services);
        FolderNode playa = tree.Root.Children.Single(node => node.Name == "1989.08.11 Playa");
        FolderNode nieve = tree.Root.Children.Single(node => node.Name == "1992.02.00 Nieve");

        Assert.True(playa.HasNote);
        Assert.Equal("1989.08.11 Playa · 3 fotos", playa.RowToolTip);
        Assert.Equal("1989.08.11 Playa, 3 fotos, con nota", playa.AccessibleName);
        Assert.Equal("1992.02.00 Nieve, 2 fotos", nieve.AccessibleName);
        services.CloseCollection();
    }

    /// <summary>Filas marcadas como seleccionadas: la raíz y las carpetas que lo estén.</summary>
    private static IEnumerable<FolderNode> Marked(FolderTreeViewModel tree)
    {
        if (tree.Root.IsSelected)
            yield return tree.Root;

        foreach (FolderNode node in Descendants(tree.Root))
        {
            if (node.IsSelected)
                yield return node;
        }
    }

    private static IEnumerable<FolderNode> Descendants(FolderNode node)
    {
        foreach (FolderNode child in node.Children)
        {
            yield return child;
            foreach (FolderNode grandchild in Descendants(child))
                yield return grandchild;
        }
    }
}
