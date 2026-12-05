using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>
/// Cabecera de la vista previa (tareas 26 y 28): fecha de la foto, enlace a su carpeta y el salto
/// por el historial de navegación.
/// </summary>
public class PreviewHeaderTests
{
    [Fact]
    public async Task OpenSelectedFolder_LeavesFiltersSelectsFocusedPhotoAndPushesHistory()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        var shell = new ShellViewModel(services);
        shell.RegisterSource(Screen.Browser, browser);

        // Se navega con un filtro (año): las fotos de 1992, en «1992.02.00 Nieve».
        browser.Filter.Apply(new PhotoFilter { YearFrom = 1992, YearTo = 1992 });
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        // Se enfoca una foto que no es la primera: tras el salto debe volver a quedar seleccionada.
        browser.Grid.SelectSingle(browser.Grid.Cells[1]);
        long selected = browser.Grid.Current!.PhotoId;

        Assert.True(browser.CanOpenSelectedFolder);
        Assert.Equal("1992.02.00 Nieve", browser.Preview.FolderName);
        int before = shell.History.Count;

        browser.OpenSelectedFolderCommand.Execute(null);

        // Sale del filtro: solo queda el ámbito de la carpeta, sin subcarpetas.
        Assert.Equal("1992.02.00 Nieve", browser.Filter.Filter.FolderRelPath);
        Assert.False(browser.Filter.Filter.IncludeSubfolders);
        Assert.Null(browser.Filter.Filter.YearFrom);
        // Y el árbol queda resaltando esa carpeta.
        Assert.Equal("1992.02.00 Nieve", browser.Tree.Selected!.RelPath);
        // El salto es un paso de historial propio.
        Assert.Equal(before + 1, shell.History.Count);

        // La foto enfocada vuelve seleccionada y visible (no la primera de la carpeta).
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        Assert.Equal(selected, browser.Grid.Current!.PhotoId);
        Assert.Contains(browser.Grid.Current, browser.Grid.Selection);

        // Atrás devuelve a los filtros previos.
        shell.GoBackCommand.Execute(null);
        Assert.Equal(1992, browser.Filter.Filter.YearFrom);
        Assert.Equal(1992, browser.Filter.Filter.YearTo);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task AlreadyInFolder_ShowsNameWithoutLink()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1992.02.00 Nieve" }, includeSubfolders: false);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        browser.Grid.SelectSingle(browser.Grid.Cells[0]);

        Assert.False(browser.CanOpenSelectedFolder);
        Assert.False(browser.OpenSelectedFolderCommand.CanExecute(null));
        Assert.True(browser.ShowSelectedFolderAsText);
        Assert.Equal("1992.02.00 Nieve", browser.Preview.FolderName);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task SameFolderWithSubfolders_ShowsLink()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1992.02.00 Nieve" }, includeSubfolders: true);
        browser.Preview.SetHeader(new[]
        {
            new PreviewItem(1, "nieve-1.jpg") { FolderRelPath = "1992.02.00 Nieve", FolderName = "1992.02.00 Nieve" },
        });

        // Incluir subcarpetas cambia lo que muestra la rejilla: ir allí no es un no-op.
        Assert.True(browser.CanOpenSelectedFolder);
        Assert.True(browser.OpenSelectedFolderCommand.CanExecute(null));
        Assert.False(browser.ShowSelectedFolderAsText);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task SameFolderWithPersonFilter_ShowsLink()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        long personId = services.Session!.Db.Catalog.CreatePerson("Carlos");
        var browser = new BrowserViewModel(services);
        // Esta prueba fija la cabecera a mano: la rejilla no debe pisarla con un filtro sin fotos.
        browser.Workspace.AutoApplyOnFilterChange = false;
        browser.Filter.Apply(new PhotoFilter
        {
            FolderRelPath = "1992.02.00 Nieve",
            IncludeSubfolders = false,
            PersonIds = new[] { personId },
        });
        browser.Preview.SetHeader(new[]
        {
            new PreviewItem(1, "nieve-1.jpg") { FolderRelPath = "1992.02.00 Nieve", FolderName = "1992.02.00 Nieve" },
        });

        Assert.True(browser.CanOpenSelectedFolder);
        Assert.True(browser.OpenSelectedFolderCommand.CanExecute(null));

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task WholeCollection_ShowsLink()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.ClearAll();
        browser.Preview.SetHeader(new[]
        {
            new PreviewItem(1, "nieve-1.jpg") { FolderRelPath = "1992.02.00 Nieve", FolderName = "1992.02.00 Nieve" },
        });

        // La rejilla muestra toda la colección, no esa carpeta sola: el salto cambia la vista.
        Assert.True(browser.CanOpenSelectedFolder);
        Assert.True(browser.OpenSelectedFolderCommand.CanExecute(null));
        Assert.False(browser.ShowSelectedFolderAsText);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task MultipleFolderSelection_ShowsLink()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1989.08.11 Playa", "1992.02.00 Nieve" }, includeSubfolders: true);
        browser.Preview.SetHeader(new[]
        {
            new PreviewItem(1, "nieve-1.jpg") { FolderRelPath = "1992.02.00 Nieve", FolderName = "1992.02.00 Nieve" },
        });

        // Con varias carpetas seleccionadas, ir a una sola cambia lo que muestra la rejilla.
        Assert.True(browser.CanOpenSelectedFolder);
        Assert.True(browser.OpenSelectedFolderCommand.CanExecute(null));

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public async Task SinglePhoto_ExposesEffectiveDateFromFolder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var browser = new BrowserViewModel(services);
        browser.Filter.SetFolders(new[] { "1992.02.00 Nieve" }, includeSubfolders: true);
        await browser.Grid.ApplyAsync(browser.Filter.Filter);
        browser.Grid.SelectSingle(browser.Grid.Cells[0]);
        await browser.WaitForPreviewHeaderAsync();

        Assert.Equal("febrero de 1992", browser.Preview.HeaderDate);
        Assert.Equal("1992.02.00 Nieve", browser.Preview.FolderName);
        Assert.Contains("febrero de 1992", browser.Preview.HeaderToolTip);

        browser.Dispose();
        services.CloseCollection();
    }

    [Fact]
    public void Show_DateWithSeveralPhotos_OnlyWhenAllShareIt()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var panel = new PreviewPanelViewModel(services);

        panel.Show(new[]
        {
            new PreviewItem(1, "a.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1990" },
            new PreviewItem(2, "b.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1990" },
        });
        Assert.Equal("1990", panel.HeaderDate);
        Assert.Equal("A", panel.FolderName);
        Assert.Equal("A", panel.FolderRelPath);

        panel.Show(new[]
        {
            new PreviewItem(1, "a.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1990" },
            new PreviewItem(2, "b.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1991" },
        });
        Assert.Null(panel.HeaderDate);
        Assert.Equal("A", panel.FolderName);

        panel.Show(new[]
        {
            new PreviewItem(1, "a.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1990" },
            new PreviewItem(2, "b.jpg") { FolderRelPath = "B", FolderName = "B", DateText = "1990" },
        });
        Assert.Equal("1990", panel.HeaderDate);
        Assert.Null(panel.FolderName);
        Assert.Null(panel.FolderRelPath);

        panel.Show(new[] { new PreviewItem(3, "c.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "1990" } });
        Assert.Equal("1990", panel.HeaderDate);
        Assert.Equal("A", panel.FolderName);

        panel.Dispose();
    }
}
