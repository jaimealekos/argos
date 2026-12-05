using System.IO;
using System.Windows;
using System.Windows.Controls;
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
/// Tarea 38: la Línea temporal es la vista de Carpetas con la columna de años en vertical
/// (docs/diseno-grafico/tarea-38-linea-temporal.md §15). Deja capturas en
/// <c>tests/Argos.App.VisualTests/out</c>, en tema oscuro y claro, a 220, 320 y 480 px.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class TimelineVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public TimelineVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task FreshTab_SelectsTheBusiestDecadeAndPaintsTheFirstPhotoInThePreview()
    {
        using var tmp = new TempCollection();
        WriteTimelineCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        int selectedDecade = -1;
        bool previewPainted = false;

        try
        {
            _host.Run(() =>
            {
                var view = new TimelineView(services);
                var window = NewWindow(view);
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var viewModel = (TimelineViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.HasSelection, TimeSpan.FromSeconds(20));
                    WaitForContent(viewModel);

                    // §15.1: la década con más fotos (1980, con 3) y la primera foto en la vista previa.
                    selectedDecade = viewModel.SelectedDecade ?? -1;
                    previewPainted = !viewModel.Preview.IsEmpty && viewModel.Preview.Title != "Vista previa";

                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    Save(view, "tarea38-timeline-abierta-dark.png");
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

        Assert.Equal(1980, selectedDecade);
        Assert.True(previewPainted, "la vista previa no pinta la primera foto del periodo");
    }

    [Fact]
    public async Task Captures_ColumnAt220_320_480_InBothThemes()
    {
        using var tmp = new TempCollection();
        WriteTimelineCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        List<string> saved = new();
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
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.HasSelection, TimeSpan.FromSeconds(20));
                    WaitForContent(viewModel);

                    foreach (int width in new[] { 220, 320, 480 })
                        saved.Add(CaptureAt(view, window, viewModel, width, "dark"));

                    _host.App.Resources.MergedDictionaries[0] = LightTheme();
                    view.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    foreach (int width in new[] { 220, 320, 480 })
                        saved.Add(CaptureAt(view, window, viewModel, width, "light"));

                    _host.App.Resources.MergedDictionaries[0] = dark;

                    // §15.3: a 220 px la pista de las barras nunca baja de 92 px (§3).
                    var list = (ListBox)((TimelineLeftPane)view.WorkspaceControl.LeftPane!).FindName("YearsList")!;
                    Border? track = FindByName<Border>(list, "Track");
                    Assert.True(track is not null && track.ActualWidth >= 92,
                        $"la pista de las barras mide {track?.ActualWidth:0} px a 220");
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

        Assert.Equal(6, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    [Fact]
    public async Task SingleYearDecadeAndUndated_CapturesAndSelectsWithoutBreaking()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1968.05.05 Uno/1968-a.jpg");
        tmp.WriteJpeg("1968.05.05 Uno/1968-b.jpg");
        tmp.WriteJpeg("Sin fecha/sin-fecha.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        bool singleYearDecade = false;
        bool decadeSelectedFromLeft = false;
        bool undatedSelectedWithoutBar = false;

        try
        {
            _host.Run(() =>
            {
                var view = new TimelineView(services);
                var window = NewWindow(view);
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var viewModel = (TimelineViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Rows.Count > 0, TimeSpan.FromSeconds(20));

                    // §15.2: 1968 es una década de un solo año: la lista no inventa filas antes ni
                    // después de la única foto (solo «Años 60» y «1968»).
                    singleYearDecade = viewModel.ScrollRows.Count == 2
                        && viewModel.Rows[0].Kind == TimelineRowKind.Decade
                        && viewModel.Rows[1] is { Kind: TimelineRowKind.Year, YearText: "1968" }
                        && !viewModel.Rows.Any(row => row.Kind is TimelineRowKind.Gap or TimelineRowKind.EmptyYear);

                    _ = viewModel.SelectYearAsync(1968);
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.SelectedYear == 1968, TimeSpan.FromSeconds(10));
                    WaitForContent(viewModel);
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    Save(view, "tarea38-timeline-1968-dark.png");

                    // §15.5: ← desde un año elige su década.
                    _ = viewModel.MoveToDecadeAsync();
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.SelectedDecade == 1960, TimeSpan.FromSeconds(10));
                    decadeSelectedFromLeft = viewModel.SelectedDecade == 1960 && viewModel.SelectedYear is null;
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    Save(view, "tarea38-timeline-decada-dark.png");

                    // §15.6: «Sin fecha» fija al pie, sin barra.
                    _ = viewModel.SelectUndatedAsync();
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.UndatedSelected, TimeSpan.FromSeconds(10));
                    WaitForContent(viewModel);
                    TimelineRow? undated = viewModel.UndatedRow;
                    undatedSelectedWithoutBar = undated is { IsSelected: true, HasBar: false };
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    Save(view, "tarea38-timeline-sin-fecha-dark.png");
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

        Assert.True(singleYearDecade, "la década de un solo año no sale como «Años 60» + «1968»");
        Assert.True(decadeSelectedFromLeft, "← desde un año no elige su década");
        Assert.True(undatedSelectedWithoutBar, "«Sin fecha» no queda seleccionada sin barra");
    }

    /// <summary>Espera a que la rejilla tenga celdas y la vista previa haya pintado su imagen.</summary>
    private void WaitForContent(TimelineViewModel viewModel)
    {
        StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0, TimeSpan.FromSeconds(20));
        StaPump.PumpUntil(_host.Dispatcher,
            () => viewModel.Preview.Tiles.Count > 0
                && viewModel.Preview.Tiles.All(tile => tile.HasImage || tile.HasError),
            TimeSpan.FromSeconds(20));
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

    /// <summary>Fija el ancho, repinta y guarda una captura del ancho pedido.</summary>
    private string CaptureAt(TimelineView view, Window window, TimelineViewModel viewModel, int width, string theme)
    {
        viewModel.SaveYearsWidth(width);
        view.WorkspaceControl.RefreshLeftWidth();
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        return Save(view, $"tarea38-timeline-{theme}-{width}.png");
    }

    private static Window NewWindow(TimelineView view) => new()
    {
        Content = view,
        Width = 1400,
        Height = 820,
        WindowStyle = WindowStyle.None,
        ShowInTaskbar = false,
        ShowActivated = false,
    };

    private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match && match.Name == name)
                return match;
            T? found = FindByName<T>(child, name);
            if (found is not null)
                return found;
        }

        return null;
    }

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
