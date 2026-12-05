using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Selección múltiple del árbol de carpetas (tarea 31, docs/DISENO.md §14.2.4): clic, Ctrl+clic,
/// Mayús+clic, Ctrl+Mayús+clic, intervalo visible tras plegar/desplegar y el historial.
/// </summary>
public class FolderTreeSelectionTests
{
    [Fact]
    public async Task Click_SelectsOnlyThatFolder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        tree.SelectSingle(playa);

        Assert.Same(playa, tree.Selected);
        Assert.Equal(new[] { playa }, Marked(tree));
        services.CloseCollection();
    }

    [Fact]
    public async Task CtrlClick_AddsThenRemovesKeepingTheOthers()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        tree.SelectSingle(playa);

        tree.ToggleSelection(nieve);
        Assert.Equal(new[] { playa, nieve }, Marked(tree));
        Assert.Same(nieve, tree.Selected);

        tree.ToggleSelection(playa);
        Assert.Equal(new[] { nieve }, Marked(tree));
        services.CloseCollection();
    }

    [Fact]
    public async Task ShiftClick_SelectsTheVisibleRangeFromTheAnchor()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        FolderNode caja = Folder(tree, "Caja 2");
        tree.SelectSingle(playa);

        tree.ExtendSelection(caja);

        Assert.Equal(new[] { playa, nieve, caja }, Marked(tree));
        Assert.Same(caja, tree.Selected);
        Assert.False(tree.Root.IsSelected);
        services.CloseCollection();
    }

    [Fact]
    public async Task CtrlShiftClick_AddsTheRangeToTheSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        FolderNode caja = Folder(tree, "Caja 2");
        tree.SelectSingle(playa);
        tree.ToggleSelection(nieve);          // ancla en Nieve

        tree.AddRange(caja);                  // añade Nieve..Caja 2 sin perder Playa

        Assert.Equal(new[] { playa, nieve, caja }, Marked(tree));
        services.CloseCollection();
    }

    [Fact]
    public async Task Range_AfterCollapseAndExpand_OnlyUsesVisibleRows()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        FolderNode caja = Folder(tree, "Caja 2");
        FolderNode child = caja.Children.Single();
        caja.IsExpanded = true;

        tree.SelectSingle(playa);
        tree.ExtendSelection(child);
        Assert.Equal(new[] { playa, nieve, caja, child }, Marked(tree));

        // Al plegar, el hijo desaparece y el intervalo vuelve a parar en la carpeta padre.
        caja.IsExpanded = false;
        tree.SelectSingle(playa);
        tree.ExtendSelection(caja);

        Assert.Equal(new[] { playa, nieve, caja }, Marked(tree));
        Assert.False(child.IsSelected);
        services.CloseCollection();
    }

    [Fact]
    public async Task CtrlSpace_TogglesTheFocusedRow()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        tree.SelectSingle(playa);

        tree.MoveFocusOnly(1);                // Ctrl+↓: solo el foco, a Nieve
        Assert.Equal(new[] { playa }, Marked(tree));

        tree.ToggleFocused();                 // Ctrl+Espacio añade la fila con el foco

        Assert.Equal(new[] { playa, nieve }, Marked(tree));
        services.CloseCollection();
    }

    [Fact]
    public async Task SelectedFolderPaths_SkipsFoldersContainedInAnotherAndRootMeansAll()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode caja = Folder(tree, "Caja 2");
        FolderNode child = caja.Children.Single();
        tree.SelectSingle(caja);
        tree.ToggleSelection(child);

        Assert.Equal(new[] { "Caja 2" }, tree.SelectedFolderPaths());

        tree.SelectSingle(tree.Root);
        Assert.Empty(tree.SelectedFolderPaths());
        services.CloseCollection();
    }

    [Fact]
    public async Task MultipleFolders_ShowTheirPhotosGroupedWithoutDuplicates()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);

        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, SelectTwo(browser));

        await browser.Grid.ApplyAsync(browser.Filter.Filter);

        Assert.Equal(5, browser.Grid.Cells.Count);
        Assert.Equal(5, browser.Grid.Cells.Select(cell => cell.PhotoId).Distinct().Count());
        Assert.Equal("Playa", browser.Grid.Cells[0].GroupTitle);
        Assert.Equal("Nieve", browser.Grid.Cells[3].GroupTitle);

        // Dos carpetas anidadas no duplican: manda la de arriba.
        FolderNode caja = Folder(browser.Tree, "Caja 2");
        browser.Tree.SelectSingle(caja);
        browser.Tree.ToggleSelection(caja.Children.Single());
        Assert.Equal(new[] { "Caja 2" }, browser.Tree.SelectedFolderPaths());

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task Capture_RestoresTheMultipleFolderSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var browser = new BrowserViewModel(services);

        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, SelectTwo(browser));
        await browser.ApplyCurrentAsync();

        NavigationState captured = browser.Capture();
        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, captured.Filter!.FolderRelPaths);

        // Cambia a toda la colección y vuelve atrás: el historial rehace toda la selección.
        browser.Tree.SelectSingle(browser.Tree.Root);
        await browser.ApplyCurrentAsync();
        Assert.Empty(browser.Filter.Filter.FolderRelPaths);

        browser.Restore(captured);
        await browser.ApplyCurrentAsync();

        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, browser.Tree.SelectedFolderPaths());
        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, browser.Filter.Filter.FolderRelPaths);
        Assert.Equal(2, browser.Tree.Selection.Count);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task MoveFocus_WithShiftExtendsTheRangeFromTheAnchor()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        FolderNode playa = Folder(tree, "1989.08.11 Playa");
        FolderNode nieve = Folder(tree, "1992.02.00 Nieve");
        FolderNode caja = Folder(tree, "Caja 2");
        tree.SelectSingle(playa);

        tree.MoveFocus(1, extend: true);
        Assert.Equal(new[] { playa, nieve }, Marked(tree));

        tree.MoveFocus(1, extend: true);
        Assert.Equal(new[] { playa, nieve, caja }, Marked(tree));
        services.CloseCollection();
    }

    [Fact]
    public async Task CtrlClickOnRoot_KeepsTheWholeCollectionExclusive()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        tree.SelectSingle(Folder(tree, "1989.08.11 Playa"));
        tree.ToggleSelection(tree.Root);

        Assert.Same(tree.Root, tree.Selected);
        Assert.Equal(new[] { tree.Root }, Marked(tree));
        Assert.Equal("Toda la colección", tree.HeaderTitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task MultipleSelection_SurvivesTreeReload()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        var tree = new FolderTreeViewModel(services);

        tree.SelectSingle(Folder(tree, "1989.08.11 Playa"));
        tree.ToggleSelection(Folder(tree, "1992.02.00 Nieve"));
        tree.Reload();

        Assert.Equal(2, tree.Selection.Count);
        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, tree.SelectedFolderPaths());
        Assert.Equal("2 carpetas · 5 fotos", tree.HeaderTitle);
        services.CloseCollection();
    }

    [Fact]
    public async Task GoBack_WithRealHistory_RestoresTheMultipleSelection()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        var shell = new ShellViewModel(services);
        shell.RegisterSource(Screen.Browser, browser);

        browser.Tree.SelectSingle(Folder(browser.Tree, "1989.08.11 Playa"));
        browser.Tree.ToggleSelection(Folder(browser.Tree, "1992.02.00 Nieve"));
        await browser.ApplyCurrentAsync();

        shell.NavigateCommand.Execute(Screen.People);
        shell.GoBackCommand.Execute(null);
        await browser.ApplyCurrentAsync();

        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, browser.Tree.SelectedFolderPaths());
        Assert.Equal(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, browser.Filter.Filter.FolderRelPaths);

        browser.Dispose();
        services.CloseCollection();
    }

    /// <summary>Selecciona con Ctrl las dos carpetas de la colección de prueba y devuelve sus rutas.</summary>
    private static IReadOnlyList<string> SelectTwo(BrowserViewModel browser)
    {
        browser.Tree.SelectSingle(Folder(browser.Tree, "1989.08.11 Playa"));
        browser.Tree.ToggleSelection(Folder(browser.Tree, "1992.02.00 Nieve"));
        return browser.Tree.SelectedFolderPaths();
    }

    private static FolderNode Folder(FolderTreeViewModel tree, string name) =>
        tree.Root.Children.First(node => node.Name == name);

    /// <summary>Filas marcadas como seleccionadas, en orden del árbol (raíz incluida).</summary>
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
