using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Printing;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

#pragma warning disable WPF0001

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 118: la barra superior deja la búsqueda a la derecha, con Registro e Imprimir pegados a
/// su izquierda, y las ventanas nuevas se construyen con los pinceles de Argos en los dos temas.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class Tarea118PrintVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea118PrintVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void TopBarPutsSearchOnTheRightWithPrintAndLogBesideIt()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            var window = new MainWindow(services, new ShellViewModel(services));

            var prepare = (Button)window.FindName("PrepareButton");
            var log = (Button)window.FindName("PrintLogButton");
            var search = (FrameworkElement)window.FindName("SearchBox");

            Assert.Equal("\uE749", prepare.Content);
            Assert.Equal("\uE81C", log.Content);
            Assert.Equal("Preparar e imprimir (Ctrl+P)", prepare.ToolTip);
            Assert.Equal("Registro de impresión (Ctrl+Mayús+P)", log.ToolTip);
            Assert.Equal(HorizontalAlignment.Right, search.HorizontalAlignment);

            // Imprimir y Registro comparten panel: el orden es el de sus hijos.
            var buttons = (Panel)prepare.Parent;
            Assert.Same(buttons, log.Parent);
            Assert.True(buttons.Children.IndexOf(prepare) < buttons.Children.IndexOf(log),
                "Imprimir debe quedar a la izquierda del Registro.");
            Assert.True(Grid.GetColumn(buttons) < Grid.GetColumn(search),
                "Registro debe quedar pegado a la izquierda de la búsqueda.");
        });
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void PrepareAndPrintLogWindowsBuildWithTheActiveTheme(string palette)
    {
        _host.Run(() => WithTheme(palette, () =>
        {
            var close = new DispatcherTimer(DispatcherPriority.Background, _host.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(150),
            };
            close.Tick += (_, _) => CloseVisibleWindow();
            close.Start();
            try
            {
                using var tmp = new TempCollection();
                var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
                PrepareWindow.Show(null, Solid(120, 80), 120, 80);
                PrintLogWindow.Show(services, null);
            }
            finally
            {
                close.Stop();
            }
        }));
    }

    private void CloseVisibleWindow()
    {
        Window? window = Application.Current.Windows.OfType<Window>().FirstOrDefault(candidate => candidate.IsVisible);
        window?.Close();
    }

    private void WithTheme(string palette, Action action)
    {
        ResourceDictionary original = _host.App.Resources.MergedDictionaries.First(IsColorsDictionary);
        try
        {
            ReplaceColors(new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/Argos;component/Theme/Colors.{palette}.xaml",
                    UriKind.Absolute),
            });
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            action();
        }
        finally
        {
            ReplaceColors(original);
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        }
    }

    private void ReplaceColors(ResourceDictionary colors)
    {
        var dictionaries = _host.App.Resources.MergedDictionaries;
        for (int index = dictionaries.Count - 1; index >= 0; index--)
        {
            if (IsColorsDictionary(dictionaries[index]))
                dictionaries.RemoveAt(index);
        }

        dictionaries.Insert(0, colors);
    }

    private static bool IsColorsDictionary(ResourceDictionary dictionary) =>
        dictionary.Source is { } source
        && source.OriginalString.Contains("/Theme/Colors.", StringComparison.Ordinal)
        && !source.OriginalString.Contains("Colors.Shared", StringComparison.Ordinal);

    private static BitmapSource Solid(int width, int height)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 90;
            pixels[offset + 1] = 120;
            pixels[offset + 2] = 160;
            pixels[offset + 3] = 255;
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
