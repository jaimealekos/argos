using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Queries;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 16: la ficha de persona usaba `Argos.Button.Subtle` (alto 40) y quedaba recortada a una
/// franja; el retrato y el nombre solo se veían al pasar el puntero. Esta prueba compone la
/// plantilla real de `PeopleView` y mide la ficha, el retrato 3:4 y el nombre.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class PersonTileVisualTests
{
    private const string LongName = "María de la Concepción Lema Ruiz y Fernández de Castro";

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public PersonTileVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void PersonCard_WithPortraitAndLongName_FitsTheTileWithoutClipping()
    {
        _host.Run(() =>
        {
            BitmapSource portrait = CreatePortrait(144, 192);
            var card = new PersonCard(new PersonSummary(1, LongName, 1234, 1958, 2019, CoverFaceId: null))
            {
                Portrait = portrait,
            };

            Window window = ShowTile(card, typeof(PersonCard), out ContentControl host);
            try
            {
                Button tile = Assert.Single(FindDescendants<Button>(host));
                double expectedWidth = (double)_host.App.FindResource("Argos.Width.PersonTile");
                double expectedHeight = (double)_host.App.FindResource("Argos.Height.PersonTile");

                Assert.Equal(expectedWidth, tile.ActualWidth, 1);
                Assert.Equal(expectedHeight, tile.ActualHeight, 1);
                Assert.Equal(card.AccessibleName, AutomationProperties.GetName(tile));
                Assert.Equal("María de la Concepción Lema Ruiz y Fernández de Castro, 1.234 fotos, de 1958 a 2019",
                    card.AccessibleName);

                Image image = Assert.Single(FindDescendants<Image>(tile));
                Assert.Same(portrait, image.Source);
                Assert.Equal(Stretch.Uniform, image.Stretch);
                Assert.Equal((double)_host.App.FindResource("Argos.Width.Portrait"), image.ActualWidth, 1);
                Assert.Equal((double)_host.App.FindResource("Argos.Height.Portrait"), image.ActualHeight, 1);
                AssertInside(Bounds(image, tile), tile.ActualWidth, tile.ActualHeight, "retrato");

                TextBlock name = Assert.Single(FindDescendants<TextBlock>(tile), t => t.Text == LongName);
                Assert.True(name.IsVisible, "El nombre no está visible sin pasar el puntero.");
                Assert.True(name.ActualHeight > 0, "El nombre mide 0 de alto.");
                AssertInside(Bounds(name, tile), tile.ActualWidth, tile.ActualHeight, "nombre");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PersonCard_WithoutPortrait_ShowsInitialsOnTheSameTile()
    {
        _host.Run(() =>
        {
            var card = new PersonCard(new PersonSummary(2, "Carlos Lema", 1, FirstYear: null, LastYear: null, CoverFaceId: null));

            Window window = ShowTile(card, typeof(PersonCard), out ContentControl host);
            try
            {
                Button tile = Assert.Single(FindDescendants<Button>(host));
                Assert.Equal((double)_host.App.FindResource("Argos.Height.PersonTile"), tile.ActualHeight, 1);

                TextBlock initials = Assert.Single(FindDescendants<TextBlock>(tile), t => t.Text == card.Initials);
                Assert.True(initials.IsVisible, "Las iniciales no se ven cuando no hay retrato.");
                AssertInside(Bounds(initials, tile), tile.ActualWidth, tile.ActualHeight, "iniciales");

                Assert.DoesNotContain(FindDescendants<Image>(tile), image => image.Source is not null);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PersonCard_WithPointerOver_ShowsThePortraitStroke()
    {
        _host.Run(() =>
        {
            var card = new PersonCard(new PersonSummary(3, "Carlos Lema", 1, null, null, null));

            Window window = ShowTile(card, typeof(PersonCard), out ContentControl host);
            try
            {
                Button tile = Assert.Single(FindDescendants<Button>(host));
                Border stroke = Assert.Single(FindDescendants<Border>(tile), b => b.Name == "PortraitStroke");
                Assert.Equal(Visibility.Collapsed, stroke.Visibility);

                SetIsMouseOver(tile, true);
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                window.UpdateLayout();

                Assert.Equal(Visibility.Visible, stroke.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void UnnamedFacesTile_IsTheSameCardWithFacesGlyph()
    {
        _host.Run(() =>
        {
            var tile = new UnnamedFacesTile("Caras sin nombre", "6.000 caras");

            Window window = ShowTile(tile, typeof(UnnamedFacesTile), out ContentControl host);
            try
            {
                Button button = Assert.Single(FindDescendants<Button>(host));
                Assert.Equal((double)_host.App.FindResource("Argos.Height.PersonTile"), button.ActualHeight, 1);
                Assert.Equal("Caras sin nombre, 6.000 caras", AutomationProperties.GetName(button));

                string glyph = (string)_host.App.FindResource("Argos.Glyph.Faces");
                TextBlock icon = Assert.Single(FindDescendants<TextBlock>(button), t => t.Text == glyph);
                Assert.True(icon.IsVisible);
                Assert.Equal(40, icon.FontSize);
                Assert.Single(FindDescendants<TextBlock>(button), t => t.Text == "Caras sin nombre");
                Assert.Single(FindDescendants<TextBlock>(button), t => t.Text == "6.000 caras");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PeopleView_PutsTheUnnamedFacesTileFirstInTheGrid()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            var view = new PeopleView(services);
            var person = new PersonCard(new PersonSummary(1, "Carlos", 1, null, null, null));
            view.DataContext = new TilesData
            {
                Tiles = [new UnnamedFacesTile("Caras sin nombre", "6.000 caras"), person],
            };

            var window = new Window
            {
                Content = view,
                Width = 800,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            try
            {
                WrapPanel panel = Assert.Single(FindDescendants<WrapPanel>(view));
                Assert.Equal(2, panel.Children.Count);
                Assert.IsType<UnnamedFacesTile>(panel.Children[0].GetValue(FrameworkElement.DataContextProperty));
                Button first = Assert.Single(FindDescendants<Button>(panel.Children[0]));
                Assert.Equal((double)_host.App.FindResource("Argos.Height.PersonTile"), first.ActualHeight, 1);
                string glyph = (string)_host.App.FindResource("Argos.Glyph.Faces");
                Assert.Single(FindDescendants<TextBlock>(first), t => t.Text == glyph);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Compone la plantilla de ficha de `PeopleView` con el elemento dado.</summary>
    private Window ShowTile(object item, Type dataType, out ContentControl host)
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var view = new PeopleView(services);
        var template = Assert.Single(view.Resources.Values.OfType<DataTemplate>(),
            candidate => Equals(candidate.DataType, dataType));

        host = new ContentControl
        {
            Content = item,
            ContentTemplate = template,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
        };

        var window = new Window
        {
            Content = host,
            Width = 400,
            Height = 600,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        return window;
    }

    /// <summary>
    /// Pone `IsMouseOver` como lo haría el ratón: la propiedad es de solo lectura y WPF solo deja
    /// escribirla con su clave interna.
    /// </summary>
    private static void SetIsMouseOver(UIElement element, bool value)
    {
        var field = typeof(UIElement).GetField("IsMouseOverPropertyKey",
            BindingFlags.NonPublic | BindingFlags.Static);
        var key = Assert.IsType<DependencyPropertyKey>(field?.GetValue(null));
        element.SetValue(key, value);
    }

    /// <summary>Rectángulo del elemento dentro de un ancestro visual.</summary>
    private static Rect Bounds(FrameworkElement element, Visual ancestor)
    {
        Point origin = element.TransformToAncestor(ancestor).Transform(new Point(0, 0));
        return new Rect(origin, element.RenderSize);
    }

    private static void AssertInside(Rect bounds, double width, double height, string what)
    {
        Assert.True(bounds.Height > 0, $"El {what} mide 0 de alto.");
        Assert.True(bounds.Top >= -0.5, $"El {what} empieza fuera de la ficha ({bounds.Top}).");
        Assert.True(bounds.Bottom <= height + 0.5, $"El {what} se sale por abajo: {bounds.Bottom} > {height}.");
        Assert.True(bounds.Left >= -0.5, $"El {what} empieza fuera de la ficha ({bounds.Left}).");
        Assert.True(bounds.Right <= width + 0.5, $"El {what} se sale por la derecha: {bounds.Right} > {width}.");
    }

    /// <summary>Retrato sintético con la proporción del recorte real.</summary>
    private static BitmapSource CreatePortrait(int width, int height)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = 0x60;
            pixels[index + 1] = 0x80;
            pixels[index + 2] = 0xA0;
            pixels[index + 3] = 0xFF;
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Todos los descendientes visuales del tipo dado.</summary>
    private static List<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        Collect(root, found);
        return found;
    }

    /// <summary>DataContext mínimo de la vista: solo las fichas de la rejilla.</summary>
    private sealed class TilesData
    {
        public IReadOnlyList<object> Tiles { get; init; } = Array.Empty<object>();
    }

    private static void Collect<T>(DependencyObject root, List<T> found) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
                found.Add(typed);
            Collect(child, found);
        }
    }
}
