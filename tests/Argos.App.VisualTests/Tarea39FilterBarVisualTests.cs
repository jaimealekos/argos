using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.App.Timeline;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 39: la fila de filtros a un clic (docs/diseno-grafico/tarea-39-filtros.md §9). Deja
/// capturas en <c>tests/Argos.App.VisualTests/out</c> con la rejilla a 900, 592, 560, 400 y 360 px
/// de ancho, en tema oscuro y claro, en Carpetas y en Línea temporal; y comprueba que a 360 ningún
/// grupo se sale de la barra.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class Tarea39FilterBarVisualTests
{
    private static readonly int[] GridWidths = { 900, 592, 560, 400, 360 };

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea39FilterBarVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task Carpetas_CapturesAtFiveWidthsInBothThemes_AndFitsAt360()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var saved = new List<string>();
        var overflow = new List<string>();
        try
        {
            _host.Run(() =>
            {
                ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
                var view = new BrowserView(services);
                var window = NewWindow(view);
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var viewModel = (BrowserViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));

                    foreach (int width in GridWidths)
                        saved.Add(CaptureAt(view, view.Workspace, window, width, "carpetas", "dark"));

                    overflow.AddRange(CheckFitsAt(view.Workspace, window));

                    _host.App.Resources.MergedDictionaries[0] = LightTheme();
                    view.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    foreach (int width in GridWidths)
                        saved.Add(CaptureAt(view, view.Workspace, window, width, "carpetas", "light"));
                    _host.App.Resources.MergedDictionaries[0] = dark;
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(GridWidths.Length * 2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
        Assert.True(overflow.Count == 0, "A 360 se salen de la barra: " + string.Join(", ", overflow));
    }

    [Fact]
    public async Task Timeline_CapturesAtFiveWidthsInBothThemes()
    {
        using var tmp = new TempCollection();
        WriteTimelineCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var saved = new List<string>();
        try
        {
            _host.Run(() =>
            {
                ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
                var view = new TimelineView(services);
                var window = NewWindow(view);
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var viewModel = (TimelineViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));

                    foreach (int width in GridWidths)
                        saved.Add(CaptureAt(view, view.WorkspaceControl, window, width, "timeline", "dark"));

                    _host.App.Resources.MergedDictionaries[0] = LightTheme();
                    view.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    foreach (int width in GridWidths)
                        saved.Add(CaptureAt(view, view.WorkspaceControl, window, width, "timeline", "light"));
                    _host.App.Resources.MergedDictionaries[0] = dark;
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(GridWidths.Length * 2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    /// <summary>Fija el ancho de la columna de la rejilla, repinta y guarda una captura.</summary>
    private string CaptureAt(FrameworkElement visual, PhotoWorkspace workspace, Window window, int width, string screen, string theme)
    {
        workspace.SetGridWidthForTests(width);
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        return Save(visual, $"tarea39-{screen}-{theme}-{width}.png");
    }

    /// <summary>A 360 (barra de 312) comprueba que ningún grupo se sale por la derecha de la barra.</summary>
    private List<string> CheckFitsAt(PhotoWorkspace workspace, Window window)
    {
        workspace.SetGridWidthForTests(360);
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

        FilterBar bar = workspace.FilterControlHost;
        var offenders = new List<string>();
        foreach (string name in new[] { "StarsGroup", "PickGroup", "ColorGroup", "MarksGroup", "Actions" })
        {
            if (bar.FindName(name) is not FrameworkElement element || !element.IsVisible)
                continue;

            Point right = element.TransformToAncestor(bar).Transform(new Point(element.ActualWidth, 0));
            if (right.X > bar.ActualWidth + 0.5)
                offenders.Add($"{name}={right.X:0}>{bar.ActualWidth:0}");

            // La línea que lo contiene vive en una columna de la rejilla de la barra y recorta lo que se sale de ella.
            if (VisualTreeHelper.GetParent(element) is FrameworkElement line && line != bar)
            {
                Point inLine = element.TransformToAncestor(line).Transform(new Point(element.ActualWidth, 0));
                double visible = LayoutInformation.GetLayoutSlot(line).Width;
                if (inLine.X > visible + 0.5)
                    offenders.Add($"{name} recortado en {line.Name}: {inLine.X:0}>{visible:0}");
            }
        }

        return offenders;
    }

    /// <summary>Colección con dos décadas y fotos sin fecha.</summary>
    private static void WriteTimelineCollection(TempCollection tmp)
    {
        tmp.WriteJpeg("1979.03.03 Uno/1979-a.jpg");
        tmp.WriteJpeg("1980.04.04 Dos/1980-a.jpg");
        tmp.WriteJpeg("1988.06.06 Tres/1988-a.jpg");
        tmp.WriteJpeg("1988.06.06 Tres/1988-b.jpg");
        tmp.WriteJpeg("Sin fecha/sin-fecha.jpg");
    }

    private static Window NewWindow(FrameworkElement view) => new()
    {
        Content = view,
        Width = 1600,
        Height = 900,
        WindowStyle = WindowStyle.None,
        ShowInTaskbar = false,
        ShowActivated = false,
    };

    private static ResourceDictionary LightTheme() => new()
    {
        Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml", UriKind.Absolute),
    };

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
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}.");
    }
}
