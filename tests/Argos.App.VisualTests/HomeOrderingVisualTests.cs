using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
/// Modo ordenar de Inicio (tarea 94): conmutador, clic desactivado y salida con Esc, además de una
/// captura en oscuro con el modo activo. Deja el PNG en <c>tests/Argos.App.VisualTests/out</c>.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class HomeOrderingVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public HomeOrderingVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void OrderingMode_DisablesOpenOnCardsAndEscLeavesIt()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                Assert.All(CardButtons(view), button => Assert.Same(home.OpenCommand, button.Command));

                home.IsOrdering = true;
                window.UpdateLayout();

                Assert.All(CardButtons(view), button => Assert.Null(button.Command));

                view.OrderButton.Focus();
                var escape = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                view.RaiseEvent(escape);

                Assert.False(home.IsOrdering);
                Assert.All(CardButtons(view), button => Assert.Same(home.OpenCommand, button.Command));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ReturningToHome_LeavesOrderingMode()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                home.IsOrdering = true;

                view.Visibility = Visibility.Collapsed;
                view.Visibility = Visibility.Visible;
                window.UpdateLayout();

                Assert.False(home.IsOrdering);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MoreActions_IsDisabledWhileOrdering()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                Assert.All(MoreButtons(view), button => Assert.True(button.IsEnabled));

                home.IsOrdering = true;
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

                Assert.All(MoreButtons(view), button => Assert.False(button.IsEnabled));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void AltRightAndLeft_MoveTheFocusedCard()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                home.IsOrdering = true;
                window.UpdateLayout();
                string[] initial = home.Cards.Select(card => card.Path).ToArray();

                Button first = CardButtons(view)[0];
                first.Focus();
                Assert.False(view.HandleOrderingKey(Key.System, Key.Left, alt: true));

                Assert.True(view.HandleOrderingKey(Key.System, Key.Right, alt: true));
                Assert.Equal(new[] { initial[1], initial[0], initial[2] },
                    home.Cards.Select(card => card.Path));

                Assert.True(view.HandleOrderingKey(Key.System, Key.Left, alt: true));
                Assert.Equal(initial, home.Cards.Select(card => card.Path));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Drop_FindsTheDraggedCardByPathAfterItIsReplaced()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                home.IsOrdering = true;
                window.UpdateLayout();

                CollectionCard dragged = home.Cards[0];
                CollectionCard target = home.Cards[2];
                home.Cards[0] = dragged with { PhotoCount = 42 };
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

                Assert.True(view.DropCard(dragged, target, after: true));

                string[] moved = home.Cards.Select(card => card.Path).ToArray();
                Assert.Equal(dragged.Path, moved[2]);
                Assert.Equal(target.Path, moved[1]);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RebuildDuringADrag_IsDeferredUntilTheDragEnds()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services);
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                home.IsOrdering = true;
                window.UpdateLayout();

                CollectionCard original = home.Cards[0];
                Button before = CardButtons(view)[0];
                view.BeginDrag();
                try
                {
                    home.Cards[0] = original with { PhotoCount = 42 };
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

                    Assert.Same(before, CardButtons(view)[0]);
                    Assert.Same(original, CardButtons(view)[0].Content);
                }
                finally
                {
                    view.EndDrag();
                }

                Button after = CardButtons(view)[0];
                Assert.NotSame(before, after);
                Assert.Equal(42, ((CollectionCard)after.Content).PhotoCount);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void OrderingMode_IsCapturedInDark()
    {
        string path = string.Empty;
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            using var cache = new TempLocalCache();
            var services = Services(tmp, cache);
            var home = new HomeViewModel(services) { IsOrdering = true };
            var view = new HomeView { DataContext = home };
            var window = OffscreenWindow(view);

            try
            {
                window.Show();
                window.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                path = Save((FrameworkElement)window.Content, "t94-ordenar.png");
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(new FileInfo(path).Length > 0);
    }

    private static AppServices Services(TempCollection tmp, TempLocalCache cache)
    {
        string a = Folder(tmp, "AlbumA");
        string b = Folder(tmp, "AlbumB");
        string c = Folder(tmp, "AlbumC");
        WritePreview(cache.Cache, a, 13620, 24, 40, 56, 72);
        WritePreview(cache.Cache, b, 2475, 32, 48, 64, 80);
        WritePreview(cache.Cache, c, 381, 16, 24, 32, 40);

        var services = new AppServices(
            new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(), localCache: cache.Cache);
        services.UpdateSettings(s => s with
        {
            Collections = new[]
            {
                new CollectionEntry(a, "AlbumA", DateTime.UtcNow),
                new CollectionEntry(b, "AlbumB", DateTime.UtcNow.AddDays(-1)),
                new CollectionEntry(c, "AlbumC", DateTime.UtcNow.AddDays(-2)),
            },
        });
        return services;
    }

    private static string Folder(TempCollection tmp, string name)
    {
        string path = tmp.PathOf(name);
        Directory.CreateDirectory(path);
        return path;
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

    private static List<Button> MoreButtons(DependencyObject parent)
    {
        var buttons = new List<Button>();
        CollectDescendants(parent, buttons);
        return buttons
            .Where(button => AutomationProperties.GetName(button) == "Más acciones")
            .ToList();
    }

    private static void CollectDescendants<T>(DependencyObject parent, List<T> found) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                found.Add(match);
            CollectDescendants(child, found);
        }
    }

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

    private sealed class TempLocalCache : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "argos-home-order-" + Guid.NewGuid().ToString("N"));

        public TempLocalCache()
        {
            Cache = new LocalCache(_root);
        }

        public LocalCache Cache { get; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
