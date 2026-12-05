using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Cabecera de la vista previa (tareas 26, 28, 30 y 40, docs/DISENO.md §14.5): título, fecha y
/// carpeta seguidos y alineados a la izquierda, sin solaparse con los botones, con la fecha oculta
/// por debajo del mínimo de texto. Deja capturas en <c>tests/Argos.App.VisualTests/out</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class PreviewHeaderVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public PreviewHeaderVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task Header_HidesDateWhenTextSpaceIsBelowMinimum()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        Visibility narrow = Visibility.Visible;
        Visibility wide = Visibility.Collapsed;

        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var window = new Window
            {
                Content = browser,
                Width = 900,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var viewModel = (BrowserViewModel)browser.DataContext;
            var dateGroup = browser.Workspace.FindName("HeaderDateGroup") as FrameworkElement;
            Assert.NotNull(dateGroup);
            viewModel.Preview.SetHeader(new[]
            {
                new PreviewItem(1, "f.jpg") { FolderRelPath = "A", FolderName = "A", DateText = "11 de agosto de 1989" },
            });

            window.Width = 900;
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            narrow = dateGroup!.Visibility;

            window.Width = 1600;
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            wide = dateGroup.Visibility;

            window.Close();
        });

        services.CloseCollection();
        Assert.Equal(Visibility.Collapsed, narrow);
        Assert.Equal(Visibility.Visible, wide);
    }

    [Fact]
    public async Task Header_LaysOutTitleDateAndFolderContiguousAtTheLeft()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        bool contiguous = false;
        bool noOverlap = false;
        bool linkHit = false;

        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var window = new Window
            {
                Content = browser,
                Width = 1600,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var viewModel = (BrowserViewModel)browser.DataContext;
            var container = (FrameworkElement)browser.Workspace.FindName("HeaderContainer")!;
            var title = (FrameworkElement)browser.Workspace.FindName("HeaderTitle")!;
            var separator = (FrameworkElement)browser.Workspace.FindName("HeaderDateSeparator")!;
            var date = (FrameworkElement)browser.Workspace.FindName("HeaderDateText")!;
            var folder = (FrameworkElement)browser.Workspace.FindName("HeaderFolderGroup")!;
            var link = (FrameworkElement)browser.Workspace.FindName("HeaderFolderLink")!;
            var buttons = (FrameworkElement)browser.Workspace.FindName("HeaderButtons")!;

            // Vista previa de 921 px: la cabecera queda en 900 px (márgenes 16/4 y borde 1).
            viewModel.SavePreviewWidth(921);
            TogglePreview(viewModel);
            ShowSyntheticHeader(viewModel, "1992.02.00 Nieve", "11 de agosto de 1989");
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Assert.Equal(Visibility.Visible, date.Visibility);
            Rect titleBox = Bounds(title, container);
            Rect separatorBox = Bounds(separator, container);
            Rect dateBox = Bounds(date, container);

            // El título arranca a la izquierda y la fecha queda a «8 + separador + 8» de su final.
            Assert.True(Math.Abs(titleBox.Left) < 1, $"El título no arranca a la izquierda: {titleBox.Left}.");
            double expected = 8 + separatorBox.Width + 8;
            contiguous = Math.Abs(dateBox.Left - titleBox.Right - expected) < 1;

            // El enlace recibe el clic: el hit-test de su centro pasa por el botón.
            linkHit = HitTestHits(browser, link);

            // Con poco ancho se recorta la carpeta; nunca pisa los botones.
            viewModel.SavePreviewWidth(381);
            TogglePreview(viewModel);
            ShowSyntheticHeader(viewModel, "Cajas negativos sn 2012 a 2016", "11 de agosto de 1989");
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Rect folderBox = Bounds(folder, container);
            Rect buttonsBox = Bounds(buttons, container);
            noOverlap = folderBox.Right <= buttonsBox.Left + 0.5
                && Bounds(title, container).Right <= buttonsBox.Left + 0.5;

            window.Close();
        });

        services.CloseCollection();
        Assert.True(contiguous, "La fecha no queda a 8+separador+8 del título.");
        Assert.True(noOverlap, "La carpeta o el título pisan los botones de la cabecera.");
        Assert.True(linkHit, "El clic sobre el enlace a la carpeta no lo alcanza el botón.");
    }

    [Fact]
    public async Task Preview_ShrinksWithWindow_WhenWidthIsSaved()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        double wide = 0, narrow = 0, overflow = double.NaN;
        bool sharedMenu = false;
        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var window = new Window
            {
                Content = browser,
                Width = 1600,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var viewModel = (BrowserViewModel)browser.DataContext;
            var host = (FrameworkElement)browser.Workspace.FindName("PreviewHost")!;

            // Tarea 114: el clic derecho en la foto abre el mismo menú que «Más acciones».
            var previewPane = (FrameworkElement)browser.Workspace.FindName("PreviewControl")!;
            var moreButton = (FrameworkElement)browser.Workspace.FindName("PreviewMoreButton")!;
            sharedMenu = previewPane.ContextMenu is not null && ReferenceEquals(previewPane.ContextMenu, moreButton.ContextMenu);

            // Tarea 110: con ancho guardado, estrechar la ventana encoge también la vista previa.
            viewModel.SavePreviewWidth(800);
            TogglePreview(viewModel);
            browser.UpdateLayout();
            wide = host.ActualWidth;

            window.Width = 1100;
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            narrow = host.ActualWidth;
            overflow = host.TransformToAncestor(browser).Transform(new Point(host.ActualWidth, 0)).X - browser.ActualWidth;

            window.Close();
        });

        services.CloseCollection();
        Assert.True(Math.Abs(wide - 800) < 2, $"La vista previa no respeta el ancho guardado: {wide}.");
        Assert.True(narrow < wide - 100, $"La vista previa no encoge con la ventana: {wide} → {narrow}.");
        Assert.True(overflow <= 0.5, $"La vista previa se sale por la derecha: {overflow} px.");
        Assert.True(sharedMenu, "El clic derecho en la vista previa no abre el menú de «Más acciones».");
    }

    /// <summary>
    /// Fija una cabecera sintética después de dejar terminar la carga de la cabecera real de la
    /// selección: si no, la lectura en vuelo la sobreescribiría.
    /// </summary>
    private void ShowSyntheticHeader(BrowserViewModel viewModel, string folder, string date)
    {
        StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Preview.HeaderDate is not null, TimeSpan.FromSeconds(5));
        viewModel.Preview.SetHeader(new[]
        {
            new PreviewItem(1, "f.jpg")
            {
                FolderRelPath = folder,
                FolderName = folder,
                DateText = date,
            },
        });
    }

    [Fact]
    public async Task Header_IsCapturedAtWideAndNarrowWidths()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        List<string> saved = new();
        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var window = new Window
            {
                Content = browser,
                Width = 1200,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var viewModel = (BrowserViewModel)browser.DataContext;
            // Selecciona una foto real de una carpeta con fecha para que la cabecera muestre las tres piezas.
            StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));
            viewModel.Grid.SelectSingle(viewModel.Grid.Cells.First(cell => cell.FolderRelPath == "1992.02.00 Nieve"));

            // Cabecera de 900 px: el ancho de vista previa que la deja en 900 tras márgenes y borde.
            viewModel.SavePreviewWidth(921);
            TogglePreview(viewModel);
            StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Preview.HeaderDate is not null, TimeSpan.FromSeconds(5));
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            saved.Add(Save(browser, "preview-header-900.png"));

            // Cabecera de 420 px: recorta primero la carpeta y luego el título.
            viewModel.SavePreviewWidth(441);
            TogglePreview(viewModel);
            StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Preview.HeaderDate is not null, TimeSpan.FromSeconds(5));
            browser.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            saved.Add(Save(browser, "preview-header-420.png"));

            window.Close();
        });

        services.CloseCollection();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    /// <summary>Cierra y reabre la vista previa para que la vista reaplique el ancho guardado.</summary>
    private static void TogglePreview(BrowserViewModel viewModel)
    {
        viewModel.Preview.IsOpen = false;
        viewModel.Preview.IsOpen = true;
    }

    /// <summary>Rectángulo del elemento en coordenadas del contenedor de la cabecera.</summary>
    private static Rect Bounds(FrameworkElement element, Visual ancestor)
    {
        Point topLeft = element.TransformToAncestor(ancestor).Transform(new Point(0, 0));
        return new Rect(topLeft, new Size(element.ActualWidth, element.ActualHeight));
    }

    /// <summary>Lanza un hit-test en el centro del elemento y comprueba que lo alcanza.</summary>
    private static bool HitTestHits(Visual root, FrameworkElement target)
    {
        Point center = target.TransformToAncestor(root)
            .Transform(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        HitTestResult? result = VisualTreeHelper.HitTest(root, center);
        for (DependencyObject? visual = result?.VisualHit; visual is not null; visual = VisualTreeHelper.GetParent(visual))
        {
            if (ReferenceEquals(visual, target))
                return true;
        }

        return false;
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    /// <summary>Sube desde la carpeta de salida de las pruebas hasta la raíz del repositorio.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Argos.App")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException(
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}; ejecuta las pruebas dentro del repositorio.");
    }
}
