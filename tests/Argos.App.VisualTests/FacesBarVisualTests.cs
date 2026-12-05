using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Faces;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Faces;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 64: la barra de Caras se compacta sin solapes y la fila de parecido no pisa la cifra.
/// Deja capturas en <c>tests/Argos.App.VisualTests/out</c> a 1920, 1180 y 760 de ancho para una
/// sugerencia, un grupo sin nombre y Caras sueltas.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FacesBarVisualTests
{
    private static readonly int[] Widths = { 1920, 1180, 760 };

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FacesBarVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task FacesView_CapturesThreeWidths_AndNeverOverlaps()
    {
        using var tmp = new TempCollection();
        for (int i = 0; i < 10; i++)
            tmp.WriteJpeg($"A/f{i}.jpg");

        (var services, _) = await FacesTestSupport.OpenAsync(tmp);
        Seed(services);

        var saved = new List<string>();
        var offenders = new List<string>();
        try
        {
            _host.Run(() =>
            {
                var view = new FacesView(services);
                var window = new Window
                {
                    Content = view,
                    Width = Widths[0],
                    Height = 900,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    var board = (FaceBoardViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => board.Suggestions.Count > 0, TimeSpan.FromSeconds(20));

                    CaptureGroup(view, board, board.Suggestions[0], "sugerencia", saved, offenders);
                    CaptureGroup(view, board, board.Clusters[0], "grupo", saved, offenders);
                    CaptureGroup(view, board, board.Loose!, "sueltas", saved, offenders);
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

        Assert.Equal(Widths.Length * 3, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
        Assert.True(offenders.Count == 0, "Se solapan o no caben: " + string.Join(", ", offenders));
    }

    private void CaptureGroup(FacesView view, FaceBoardViewModel board, BoardGroupItem group, string label,
        List<string> saved, List<string> offenders)
    {
        board.SelectedGroup = group;
        StaPump.PumpUntil(_host.Dispatcher, () => board.Faces.Count > 0, TimeSpan.FromSeconds(10));
        view.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

        foreach (int width in Widths)
        {
            Window window = Window.GetWindow(view)!;
            window.Width = width;
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            saved.Add(Save(view, $"tarea64-caras-{label}-{width}.png"));
            CheckBar(view, label, width, offenders);
        }
    }

    /// <summary>Comprueba que la barra visible cabe en su fila y que ningún botón se sale del panel.</summary>
    private static void CheckBar(FacesView view, string label, int width, List<string> offenders)
    {
        var row = (Grid)view.FindName("BarRow")!;
        var size = (Grid)view.FindName("SizeHost")!;
        StackPanel? panel = null;
        foreach (string name in new[] { "SuggestionActions", "ClusterActions", "LooseActions" })
        {
            if (view.FindName(name) is StackPanel candidate && candidate.Visibility == Visibility.Visible)
            {
                panel = candidate;
                break;
            }
        }

        if (panel is null)
        {
            offenders.Add($"{label} {width}: sin panel de acciones");
            return;
        }

        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        size.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double needed = panel.DesiredSize.Width + size.DesiredSize.Width + size.Margin.Left;
        if (needed > row.ActualWidth + 1)
            offenders.Add($"{label} {width}: {needed:0} > {row.ActualWidth:0}");

        foreach (Button button in Descendants<Button>(panel).Where(button => button.Visibility == Visibility.Visible))
        {
            Point right = button.TransformToAncestor(panel).Transform(new Point(button.ActualWidth, 0));
            if (right.X > panel.ActualWidth + 1)
                offenders.Add($"{label} {width}: botón {right.X:0} > {panel.ActualWidth:0}");
        }
    }

    private static void Seed(AppServices services)
    {
        long fernando = services.Session!.Db.Catalog.CreatePerson("Fernando Lema Ruiz");

        for (int i = 0; i < 5; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), fernando, 0.92 - i * 0.05);
        for (int i = 5; i < 8; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"), clusterId: 12);
        for (int i = 8; i < 10; i++)
            FacesTestSupport.AddFace(services, FacesTestSupport.PhotoId(services, $"A/f{i}.jpg"));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
                yield return typed;
            foreach (T nested in Descendants<T>(child))
                yield return nested;
        }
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
