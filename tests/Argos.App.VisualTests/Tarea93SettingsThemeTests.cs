using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Settings;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Settings;
using Xunit;

#pragma warning disable WPF0001

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 93: el diálogo de la tuerca debe verse en los dos temas y en alto contraste. ComboBox,
/// ComboBoxItem y CheckBox llevan estilos implícitos de Argos; el Expander de Ajustes usa la clave
/// Argos.Expander para no tocar las secciones de «Datos de la foto».
/// </summary>
[Collection(VisualTestCollection.Name)]
public class Tarea93SettingsThemeTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea93SettingsThemeTests(VisualTestHost host) => _host = host;

    /// <summary>
    /// Casos: cada paleta con el tema Fluent que le corresponde, cruzado con el contrario (el
    /// escenario del fallo) y el alto contraste del sistema.
    /// </summary>
    public static IEnumerable<object[]> ThemeCases =>
    [
        ["Dark", ThemeMode.None],
        ["Dark", ThemeMode.Dark],
        ["Dark", ThemeMode.Light],
        ["Light", ThemeMode.None],
        ["Light", ThemeMode.Light],
        ["Light", ThemeMode.Dark],
        ["HighContrast", ThemeMode.System],
    ];

    /// <summary>
    /// Con la paleta oscura, clara o de alto contraste, y con el tema Fluent que sea, el texto del
    /// desplegable, de la casilla y de la sección plegable usa el color del tema y contrasta con
    /// su fondo.
    /// </summary>
    [Theory]
    [MemberData(nameof(ThemeCases))]
    public void SettingsDialog_TextUsesTheActiveThemeAndHasContrast(string palette, ThemeMode themeMode)
    {
        _host.Run(() => WithTheme(palette, themeMode, () => WithDialog(dialog =>
        {
            ComboBox combo = Descendants<ComboBox>(dialog).First();
            CheckBox check = Descendants<CheckBox>(dialog).First();
            Expander expander = Descendants<Expander>(dialog).First();

            Brush card = ResourceBrush("Argos.Brush.Card");
            Brush textPrimary = ResourceBrush("Argos.Brush.TextPrimary");
            Brush textSecondary = ResourceBrush("Argos.Brush.TextSecondary");

            AssertBrush(combo.Foreground, textPrimary, "Foreground del ComboBox");
            AssertBrush(combo.Background, card, "fondo del ComboBox");
            AssertBrush(check.Foreground, textPrimary, "Foreground de la casilla");
            AssertBrush(expander.Foreground, textSecondary, "Foreground de la sección");

            (string Text, Brush Foreground) comboText = FindText(combo, "Dark");
            AssertBrush(comboText.Foreground, textPrimary, "texto del ComboBox");
            AssertContrast(comboText.Foreground, combo.Background, "texto del ComboBox");

            (string Text, Brush Foreground) checkText = FindText(check, "Modo organizar");
            AssertBrush(checkText.Foreground, textPrimary, "texto de «Modo organizar»");
            AssertContrast(checkText.Foreground, card, "texto de «Modo organizar»");

            (string Text, Brush Foreground) expanderText = FindText(expander, "Motor de análisis (avanzado)");
            AssertBrush(expanderText.Foreground, textSecondary, "texto de la sección");
            AssertContrast(expanderText.Foreground, card, "texto de la sección");

            RenderTargetBitmap rendered = Render((FrameworkElement)dialog.Content);
            bool darkSurface = Luminance(ColorOf(card)) < 0.5;

            (int min, int max, int mode) comboPixels = RegionLuminance(
                rendered, (FrameworkElement)dialog.Content, combo, new Thickness(4, 4, 44, 4));
            if (darkSurface)
            {
                Assert.True(comboPixels.mode < 100,
                    $"El fondo dibujado del ComboBox no es oscuro (luminancia dominante {comboPixels.mode}).");
                Assert.True(comboPixels.max > 150,
                    "No se ve texto claro en el ComboBox oscuro.");
            }
            else
            {
                Assert.True(comboPixels.mode > 200,
                    $"El fondo dibujado del ComboBox no es claro (luminancia dominante {comboPixels.mode}).");
                Assert.True(comboPixels.min < 100,
                    "No se ve texto oscuro en el ComboBox claro.");
            }

            (int min, int max, int mode) checkPixels = RegionLuminance(
                rendered, (FrameworkElement)dialog.Content, check, new Thickness(28, 4, 8, 4));
            if (darkSurface)
            {
                Assert.True(checkPixels.mode < 100,
                    $"El fondo de «Modo organizar» no es oscuro (luminancia dominante {checkPixels.mode}).");
                Assert.True(checkPixels.max > 150,
                    "No se ve el texto de «Modo organizar» en oscuro.");
            }
            else
            {
                Assert.True(checkPixels.mode > 200,
                    $"El fondo de «Modo organizar» no es claro (luminancia dominante {checkPixels.mode}).");
                Assert.True(checkPixels.min < 100,
                    "No se ve el texto de «Modo organizar» en claro.");
            }

            combo.IsDropDownOpen = true;
            dialog.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            var item = (ComboBoxItem?)combo.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(item);
            AssertBrush(item!.Foreground, textPrimary, "Foreground de una opción del desplegable");
            AssertBrush(item.Background, card, "fondo de una opción del desplegable");
            (string Text, Brush Foreground) itemText = FindText(item, "Light");
            AssertContrast(itemText.Foreground, item.Background, "texto de una opción del desplegable");
        })));
    }

    /// <summary>El desplegable editable (diálogos de nombre) sigue mostrando y aceptando texto.</summary>
    [Fact]
    public void EditableComboBox_KeepsItsEditorText()
    {
        _host.Run(() =>
        {
            var combo = new ComboBox
            {
                IsEditable = true,
                Text = "Pepa",
                ItemsSource = new[] { "Pepa", "Ana" },
                Width = 220,
            };
            var host = new Grid { Background = (Brush)_host.App.Resources["Argos.Brush.Card"] };
            host.Children.Add(combo);
            var window = new Window
            {
                Content = host,
                Width = 300,
                Height = 120,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                Left = -20_000,
                Top = -20_000,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            combo.ApplyTemplate();

            var editor = (TextBox)combo.Template.FindName("PART_EditableTextBox", combo);
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal("Pepa", editor.Text);

            combo.Text = "Otra";
            combo.UpdateLayout();
            Assert.Equal("Otra", editor.Text);

            window.Close();
        });
    }

    /// <summary>El estilo Argos.Expander respeta HeaderTemplate, Padding e IsEnabled.</summary>
    [Fact]
    public void ExpanderStyle_RespectsHeaderTemplatePaddingAndIsEnabled()
    {
        _host.Run(() =>
        {
            var template = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock Text='Marca de plantilla' /></DataTemplate>");
            var expander = new Expander
            {
                Style = (Style)_host.App.Resources["Argos.Expander"],
                Header = "Cabecera original",
                HeaderTemplate = template,
                Padding = new Thickness(7, 5, 3, 1),
                IsExpanded = true,
                IsEnabled = false,
                Content = new TextBlock { Text = "Contenido" },
            };
            var host = new Grid { Background = (Brush)_host.App.Resources["Argos.Brush.Card"] };
            host.Children.Add(expander);
            var window = new Window
            {
                Content = host,
                Width = 300,
                Height = 200,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
                Left = -20_000,
                Top = -20_000,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Assert.Equal("Marca de plantilla", FindText(expander, "Marca de plantilla").Text);
            var site = (Border)expander.Template.FindName("ExpandSite", expander);
            Assert.Equal(new Thickness(7, 5, 3, 1), site.Padding);
            AssertBrush(expander.Foreground, ResourceBrush("Argos.Brush.TextDisabled"),
                "Foreground de la sección desactivada");

            window.Close();
        });
    }

    /// <summary>Captura el diálogo fuera de pantalla en oscuro y en claro para revisión visual.</summary>
    [Fact]
    public void SettingsDialog_IsCapturedInDarkAndLight()
    {
        var saved = new List<string>();
        _host.Run(() =>
        {
            WithTheme("Dark", ThemeMode.Dark, () => WithDialog(dialog =>
            {
                saved.Add(Save((FrameworkElement)dialog.Content, "t93-oscuro.png"));
                saved.Add(SaveDropDown(dialog, "t93-oscuro-lista.png"));
            }));
            WithTheme("Light", ThemeMode.Light, () => WithDialog(dialog =>
                saved.Add(Save((FrameworkElement)dialog.Content, "t93-claro.png"))));
        });

        Assert.Equal(3, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0, $"La captura {path} está vacía."));
    }

    /// <summary>
    /// Captura la ficha «Datos de la foto» en oscuro: sus siete secciones conservan el Expander de
    /// serie (HeaderTemplate, Padding e IsEnabled) porque el estilo Argos.Expander solo se usa en
    /// Ajustes.
    /// </summary>
    [Fact]
    public async Task PhotoDataPanel_IsCapturedInDark()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        var saved = new List<string>();
        try
        {
            _host.Run(() =>
            {
                WithTheme("Dark", ThemeMode.Dark, () =>
                {
                    var view = new BrowserView(services);
                    var window = new Window
                    {
                        Content = view,
                        Width = 1200,
                        Height = 800,
                        ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None,
                        ShowActivated = false,
                        Left = -20_000,
                        Top = -20_000,
                    };
                    window.Show();
                    try
                    {
                        window.UpdateLayout();
                        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        var viewModel = (BrowserViewModel)view.DataContext;
                        StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Grid.Cells.Count > 0,
                            TimeSpan.FromSeconds(20));

                        viewModel.Grid.SelectSingle(viewModel.Grid.Cells[0]);
                        viewModel.Workspace.Info.IsDataOpen = true;
                        view.UpdateLayout();
                        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                        view.UpdateLayout();

                        saved.Add(Save(view.Workspace, "t93-datos.png"));
                    }
                    finally
                    {
                        window.Close();
                    }
                });
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Single(saved);
        Assert.True(new FileInfo(saved[0]).Length > 0, $"La captura {saved[0]} está vacía.");
    }

    private string SaveDropDown(SettingsDialog dialog, string fileName)
    {
        ComboBox combo = Descendants<ComboBox>(dialog).First();
        combo.IsDropDownOpen = true;
        dialog.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        dialog.UpdateLayout();

        var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
        var content = (FrameworkElement)popup.Child;
        content.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        content.UpdateLayout();
        return Save(content, fileName);
    }

    private void WithTheme(string palette, ThemeMode mode, Action action)
    {
        ThemeMode originalMode = _host.App.ThemeMode;
        ResourceDictionary original = _host.App.Resources.MergedDictionaries.First(IsColorsDictionary);
        try
        {
            ReplaceColors(new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/Argos;component/Theme/Colors.{palette}.xaml",
                    UriKind.Absolute),
            });
            _host.App.ThemeMode = mode;
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            action();
        }
        finally
        {
            ReplaceColors(original);
            _host.App.ThemeMode = originalMode;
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

    // Solo las paletas (Colors.Dark/Light/HighContrast); Colors.Shared trae claves comunes
    // (p. ej. Argos.Brush.Viewer.Veil.Dark) que no deben desaparecer al cambiar de tema.
    private static bool IsColorsDictionary(ResourceDictionary dictionary) =>
        dictionary.Source is { } source
        && source.OriginalString.Contains("/Theme/Colors.", StringComparison.Ordinal)
        && !source.OriginalString.Contains("Colors.Shared", StringComparison.Ordinal);

    private void WithDialog(Action<SettingsDialog> action)
    {
        SettingsDialog dialog = ShowDialog();
        try
        {
            action(dialog);
        }
        finally
        {
            dialog.Close();
        }
    }

    private SettingsDialog ShowDialog()
    {
        var settings = new AppSettingsStore(
            Path.Combine(Path.GetTempPath(), "argos-t93-settings-" + Guid.NewGuid().ToString("N") + ".json"));
        var dialog = new SettingsDialog(new SettingsViewModel(new AppServices(settings, new FakeDialogService())))
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Left = -20_000,
            Top = -20_000,
        };
        if (dialog.Content is Panel panel)
            panel.Background = dialog.Background;
        dialog.Show();
        dialog.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        dialog.UpdateLayout();
        return dialog;
    }

    private Brush ResourceBrush(string key) => (Brush)_host.App.Resources[key];

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static void AssertBrush(Brush? actual, Brush expected, string what)
    {
        Assert.True(actual is SolidColorBrush, $"{what}: no es un color sólido.");
        Assert.True(expected is SolidColorBrush, $"{what}: el color del tema no es sólido.");
        Assert.Equal(((SolidColorBrush)expected).Color, ((SolidColorBrush)actual!).Color);
    }

    private static void AssertContrast(Brush foreground, Brush background, string what)
    {
        var foregroundColor = ((SolidColorBrush)foreground).Color;
        var backgroundColor = ((SolidColorBrush)background).Color;
        double ratio = Contrast(foregroundColor, backgroundColor);
        Assert.True(ratio >= 4.5,
            $"{what}: contraste {ratio:0.00}:1 entre {foregroundColor} y {backgroundColor}; se exige 4,5:1.");
    }

    private static double Contrast(Color first, Color second)
    {
        double a = Luminance(first);
        double b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double channel = value / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static (string Text, Brush Foreground) FindText(DependencyObject root, string text) =>
        TryFindText(root, text)
        ?? throw new Xunit.Sdk.XunitException($"No se encontró el texto «{text}» en el árbol visual.");

    private static (string Text, Brush Foreground)? TryFindText(DependencyObject root, string text)
    {
        foreach (DependencyObject child in Children(root))
        {
            if (child is TextBlock block && block.Text == text)
                return (block.Text, block.Foreground);
            if (child is AccessText access && access.Text == text)
                return (access.Text, TextElement.GetForeground(access));
            if (TryFindText(child, text) is { } found)
                return found;
        }

        return null;
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            yield return VisualTreeHelper.GetChild(root, index);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (DependencyObject child in Children(root))
        {
            if (child is T typed)
                yield return typed;
            foreach (T descendant in Descendants<T>(child))
                yield return descendant;
        }
    }

    private static RenderTargetBitmap Render(FrameworkElement visual)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    /// <summary>Luminancia mínima, máxima y dominante de una zona del control ya dibujado.</summary>
    private static (int Min, int Max, int Mode) RegionLuminance(
        BitmapSource bitmap, FrameworkElement root, FrameworkElement element, Thickness inset)
    {
        GeneralTransform transform = element.TransformToAncestor(root);
        Point origin = transform.Transform(new Point(0, 0));
        int x = (int)Math.Ceiling(origin.X + inset.Left);
        int y = (int)Math.Ceiling(origin.Y + inset.Top);
        int width = Math.Max(1, (int)Math.Floor(element.ActualWidth - inset.Left - inset.Right));
        int height = Math.Max(1, (int)Math.Floor(element.ActualHeight - inset.Top - inset.Bottom));

        int stride = width * 4;
        var pixels = new byte[height * stride];
        bitmap.CopyPixels(new Int32Rect(x, y, width, height), pixels, stride, 0);

        var histogram = new int[256];
        int min = 255;
        int max = 0;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (pixels[index + 3] == 0)
                continue;

            int luminance = (pixels[index + 2] * 299 + pixels[index + 1] * 587 + pixels[index] * 114) / 1000;
            histogram[luminance]++;
            min = Math.Min(min, luminance);
            max = Math.Max(max, luminance);
        }

        int mode = 0;
        for (int value = 1; value < histogram.Length; value++)
        {
            if (histogram[value] > histogram[mode])
                mode = value;
        }

        return (min, max, mode);
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(visual)));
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
