using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Degradado de recorte del nombre de carpeta del árbol (tarea 36, docs/DISENO.md §14.2.1): un nombre
/// largo se funde a transparente en sus últimos 24 px —sin elipsis y sin pisar el scroll vertical— y
/// el recorte sigue al ancho real de la columna. Deja además capturas del caso recortado, en oscuro y
/// claro, en <c>tests/Argos.App.VisualTests/out</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FolderNameFadeTests
{
    private const string LongName = "Cajas negativos sn 2012 a 2016";
    private const string ShortName = "B";
    private const double NarrowWidth = 140;

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FolderNameFadeTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task LongName_FadesAndEndsBeforeTheVerticalScrollBar()
    {
        using var tmp = new TempCollection();
        WriteFadeCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            HostedTree host = Host(services, NarrowWidth);
            try
            {
                FadeTextBlock name = RowName(host.Tree, LongName);
                var row = (Grid)VisualTreeHelper.GetParent(name);
                double hueco = row.ColumnDefinitions[1].ActualWidth;

                Assert.Equal(TextTrimming.None, name.TextTrimming);
                var mask = Assert.IsType<LinearGradientBrush>(name.OpacityMask);
                Assert.InRange(mask.EndPoint.X, hueco - 0.5, hueco + 0.5);
                Assert.InRange(mask.StartPoint.X, hueco - name.FadeWidth - 0.5, hueco - name.FadeWidth + 0.5);
                Assert.NotNull(row.ToolTip);

                ScrollBar bar = VerticalBar(host.Tree);
                double barLeft = bar.TranslatePoint(new Point(0, 0), host.Tree).X;
                double nameRight = name.TranslatePoint(new Point(hueco, 0), host.Tree).X;
                Assert.True(nameRight <= barLeft,
                    $"El nombre llega a {nameRight:F1} y la barra vertical empieza en {barLeft:F1}.");

                TextBlock counter = Descendants<TextBlock>(host.Tree).First(block => block.Name == "Counter");
                Assert.Equal(HorizontalAlignment.Right, counter.HorizontalAlignment);
                double counterRight = counter.TranslatePoint(new Point(counter.ActualWidth, 0), host.Tree).X;
                Assert.True(counterRight <= barLeft,
                    $"El contador llega a {counterRight:F1} y la barra vertical empieza en {barLeft:F1}.");
            }
            finally
            {
                host.Window.Close();
            }
        });

        services.CloseCollection();
    }

    [Fact]
    public async Task ShortName_HasNoMask()
    {
        using var tmp = new TempCollection();
        WriteFadeCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            HostedTree host = Host(services, NarrowWidth);
            try
            {
                FadeTextBlock name = RowName(host.Tree, ShortName);
                Assert.Null(name.OpacityMask);
            }
            finally
            {
                host.Window.Close();
            }
        });

        services.CloseCollection();
    }

    [Fact]
    public async Task Widening_HidesTheMaskAndNarrowing_BringsItBack()
    {
        using var tmp = new TempCollection();
        WriteFadeCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            HostedTree host = Host(services, NarrowWidth);
            try
            {
                FadeTextBlock name = RowName(host.Tree, LongName);
                Assert.NotNull(name.OpacityMask);

                host.Tree.Width = 400;
                Relayout(host.Tree);
                Assert.Null(name.OpacityMask);

                host.Tree.Width = NarrowWidth;
                Relayout(host.Tree);
                Assert.NotNull(name.OpacityMask);

                // En tiempo real: estrechar más actualiza la máscara al nuevo hueco.
                host.Tree.Width = 120;
                Relayout(host.Tree);
                double hueco = ((Grid)VisualTreeHelper.GetParent(name)).ColumnDefinitions[1].ActualWidth;
                var mask = Assert.IsType<LinearGradientBrush>(name.OpacityMask);
                Assert.InRange(mask.EndPoint.X, hueco - 0.5, hueco + 0.5);
            }
            finally
            {
                host.Window.Close();
            }
        });

        services.CloseCollection();
    }

    /// <summary>El árbol real no admite scroll horizontal: así el nombre llega antes del vertical.</summary>
    [Fact]
    public async Task BrowserTree_DoesNotScrollHorizontally()
    {
        using var tmp = new TempCollection();
        WriteFadeCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            var browser = new BrowserView(services);
            var tree = (FolderTreeView)browser.LeftPane.FindName("FolderTree")!;
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(tree));
        });

        services.CloseCollection();
    }

    [Fact]
    public async Task FolderNameFade_IsCapturedInBothThemes()
    {
        using var tmp = new TempCollection();
        WriteFadeCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        List<string> saved = new();
        _host.Run(() =>
        {
            ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
            HostedTree host = Host(services, NarrowWidth);
            try
            {
                saved.Add(Save(host.Frame, "folder-fade-dark-140.png"));

                _host.App.Resources.MergedDictionaries[0] = LightTheme();
                Relayout(host.Tree);
                saved.Add(Save(host.Frame, "folder-fade-light-140.png"));
            }
            finally
            {
                _host.App.Resources.MergedDictionaries[0] = dark;
                host.Window.Close();
            }
        });

        services.CloseCollection();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    /// <summary>Colección con un nombre largo, uno corto y filas suficientes para el scroll vertical.</summary>
    private static void WriteFadeCollection(TempCollection tmp)
    {
        tmp.WriteJpeg($"{LongName}/caja-1.jpg");
        tmp.WriteJpeg($"{ShortName}/foto.jpg");
        for (int index = 1; index <= 17; index++)
            tmp.WriteJpeg($"Carpeta {index:D2}/foto.jpg");
    }

    /// <summary>Árbol de carpetas real (plantillas del navegador) a un ancho fijo, ya medido.</summary>
    private HostedTree Host(Argos.App.Shell.AppServices services, double width)
    {
        var browser = new BrowserView(services);
        var viewModel = (BrowserViewModel)browser.DataContext;
        var tree = new FolderTreeView
        {
            Width = width,
            Height = 240,
            ItemsSource = viewModel.Tree.Root.Children,
            ItemTemplate = (DataTemplate)browser.LeftPane.Resources["Argos.Browser.Folder"]!,
            ItemContainerStyle = (Style)browser.LeftPane.Resources["Argos.Browser.TreeRow"]!,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);

        var frame = new Border { Padding = new Thickness(8), Child = tree };
        frame.SetResourceReference(Border.BackgroundProperty, "Argos.Brush.Surface");

        var window = new Window
        {
            Content = frame,
            Width = width + 80,
            Height = 320,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        Relayout(tree);
        return new HostedTree(window, frame, tree);
    }

    private void Relayout(FrameworkElement element)
    {
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        element.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        element.UpdateLayout();
    }

    private static FadeTextBlock RowName(FolderTreeView tree, string folderName)
    {
        FolderTreeItem item = Descendants<FolderTreeItem>(tree)
            .First(row => row.DataContext is FolderNode node && node.Name == folderName);
        return Descendants<FadeTextBlock>(item).First(block => block.Name == "RowName");
    }

    private static ScrollBar VerticalBar(DependencyObject root) =>
        Descendants<ScrollBar>(root).First(bar => bar.Orientation == Orientation.Vertical);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                yield return match;
            foreach (T nested in Descendants<T>(child))
                yield return nested;
        }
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

    /// <summary>Ventana, marco y árbol de una prueba, para cerrar la ventana al terminar.</summary>
    private sealed record HostedTree(Window Window, Border Frame, FolderTreeView Tree);
}
