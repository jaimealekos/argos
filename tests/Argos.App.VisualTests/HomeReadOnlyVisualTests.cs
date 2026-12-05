using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Casilla «Solo lectura» de la portada (tarea 103): presencia y estado en la tarjeta, y captura en
/// oscuro. Deja el PNG en <c>tests/Argos.App.VisualTests/out</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class HomeReadOnlyVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public HomeReadOnlyVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void ReadOnlyCheckbox_ShowsTheSettingOnEachCardAndIsCapturedInDark()
    {
        string path = string.Empty;
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            string writable = Folder(tmp, "AlbumA");
            string readOnly = Folder(tmp, "AlbumB");
            WritePreview(cache.Cache, writable, 12, 40, 56, 72);
            WritePreview(cache.Cache, readOnly, 8, 32, 48);

            var services = new AppServices(
                new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(), localCache: cache.Cache);
            services.UpdateSettings(s => s with
            {
                Collections = new[]
                {
                    new CollectionEntry(writable, "AlbumA", DateTime.UtcNow),
                    new CollectionEntry(readOnly, "AlbumB", DateTime.UtcNow.AddDays(-1)) { ReadOnly = true },
                },
            });

            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                List<Button> buttons = CardButtons(view);
                Assert.Equal(2, buttons.Count);
                CheckBox first = CheckBoxOf(buttons.Single(button =>
                    ((CollectionCard)button.Content).Name == "AlbumA"));
                CheckBox second = CheckBoxOf(buttons.Single(button =>
                    ((CollectionCard)button.Content).Name == "AlbumB"));

                Assert.Equal("Solo lectura", first.Content);
                Assert.False(first.IsChecked);
                Assert.Equal("Solo lectura", second.Content);
                Assert.True(second.IsChecked);
                Assert.Same(home.ToggleReadOnlyCommand, second.Command);

                // Tarea 106: la casilla va al pie de la tarjeta, sin pisar la foto.
                Button card = buttons[0];
                CheckBox check = CheckBoxOf(card);
                Rect bounds = check.TransformToAncestor(card)
                    .TransformBounds(new Rect(check.RenderSize));
                double coverHeight = (double)view.FindResource("Argos.Home.CoverHeight");
                Assert.True(bounds.Top >= coverHeight, $"La casilla empieza en {bounds.Top}, dentro de la foto.");
                Assert.True(bounds.Bottom <= card.ActualHeight, $"La casilla se sale de la tarjeta ({bounds.Bottom}).");
                // Tarea 107: aire bajo la casilla, no pegada al borde de la tarjeta.
                Assert.True(card.ActualHeight - bounds.Bottom >= 14, $"La casilla queda a {card.ActualHeight - bounds.Bottom} px del borde; debe tener aire.");
                Assert.True(bounds.Height <= 16, $"La casilla mide {bounds.Height} px de alto; debe ser pequeña.");

                path = Save((FrameworkElement)window.Content, "t103-portada.png");
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(new FileInfo(path).Length > 0);
    }

    private static CheckBox CheckBoxOf(DependencyObject parent) =>
        FindCheckBox(parent) ?? throw new InvalidOperationException("La tarjeta no tiene casilla «Solo lectura».");

    private static CheckBox? FindCheckBox(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is CheckBox checkBox)
                return checkBox;
            CheckBox? nested = FindCheckBox(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private static void WritePreview(LocalCache cache, string path, int photos, params int[] coverWidths)
    {
        byte[][] covers = coverWidths.Select(width => SyntheticJpeg.Encode(width, width * 3 / 4)).ToArray();
        cache.WriteHomePreview(path, new HomePreview(photos, covers));
    }

    private static List<Button> CardButtons(HomeView view) =>
        view.CardsPanel.Children.OfType<Button>()
            .Where(button => button.Content is CollectionCard)
            .ToList();

    private static Window OffscreenWindow(FrameworkElement content) => new()
    {
        Content = content,
        Width = 1200,
        Height = 800,
        ShowInTaskbar = false,
        ShowActivated = false,
        WindowStyle = WindowStyle.None,
        Left = -20_000,
        Top = -20_000,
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

    private static string Folder(TempCollection tmp, string name)
    {
        string path = tmp.PathOf(name);
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class TempLocalCache : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "argos-home-readonly-" + Guid.NewGuid().ToString("N"));

        public TempLocalCache() => Cache = new LocalCache(_root);

        public LocalCache Cache { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
