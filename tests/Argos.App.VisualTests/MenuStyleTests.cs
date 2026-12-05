using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Argos.App.Common;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 14: los menús abiertos desde botones de icono heredaban la familia `Argos.Font.Icons` del
/// botón (su `PlacementTarget`) y el texto salía en cuadrados. Los estilos implícitos de
/// docs/DISENO.md §7.11 fijan la familia de texto en el propio estilo, que gana a la herencia. Estas
/// pruebas reproducen la herencia real con un botón `Argos.Button.Icon`, un submenú y un `ToolTip`.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class MenuStyleTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public MenuStyleTests(VisualTestHost host) => _host = host;

    [Fact]
    public void ContextMenuOpenedFromIconButton_ShowsTextWithTextFamily()
    {
        _host.Run(() =>
        {
            Application app = _host.App;
            var textFont = (FontFamily)app.Resources["Argos.Font.Text"];

            var button = IconButton(app);
            var item = new MenuItem { Header = "Abrir" };
            var submenu = new MenuItem { Header = "Filtros guardados" };
            var child = new MenuItem { Header = "Aplicar" };

            var menu = new ContextMenu();
            menu.Items.Add(item);
            menu.Items.Add(submenu);
            submenu.Items.Add(child);
            button.ContextMenu = menu;

            Window window = ShowWindow(button);

            ButtonMenu.Open(menu, button);
            menu.UpdateLayout();

            Assert.Equal(textFont.Source, item.FontFamily.Source);

            // El texto del Header lo pinta un TextBlock generado: debe llevar la familia de texto y medir.
            TextBlock? header = FindDescendant<TextBlock>(item, static block => block.Text == "Abrir");
            Assert.NotNull(header);
            Assert.Equal(textFont.Source, header!.FontFamily.Source);
            Assert.True(header.ActualWidth > 0, "El texto del Header mide 0; el menú no se compuso.");

            // Submenú: abre otro Popup y sus hijos deben llevar la familia de texto.
            Assert.Equal(textFont.Source, submenu.FontFamily.Source);
            Assert.Equal(textFont.Source, child.FontFamily.Source);

            menu.IsOpen = false;
            window.Close();
        });
    }

    [Fact]
    public void ToolTipOnIconButton_UsesTheTextFamily()
    {
        _host.Run(() =>
        {
            Application app = _host.App;
            var textFont = (FontFamily)app.Resources["Argos.Font.Text"];

            var button = IconButton(app);
            var tooltip = new ToolTip { Content = "Más acciones" };
            button.ToolTip = tooltip;

            Window window = ShowWindow(button);

            tooltip.IsOpen = true;
            tooltip.UpdateLayout();

            Assert.Equal(textFont.Source, tooltip.FontFamily.Source);

            TextBlock? text = FindDescendant<TextBlock>(tooltip, static _ => true);
            Assert.NotNull(text);
            Assert.Equal(textFont.Source, text!.FontFamily.Source);

            tooltip.IsOpen = false;
            window.Close();
        });
    }

    private static Button IconButton(Application app) => new()
    {
        Style = (Style)app.Resources["Argos.Button.Icon"],
        Content = "\uE712",
    };

    /// <summary>Muestra la ventana contenedora para que se resuelvan los estilos implícitos.</summary>
    private static Window ShowWindow(UIElement content)
    {
        var window = new Window
        {
            Content = content,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    /// <summary>Busca el primer descendiente visual del tipo dado que cumpla el filtro.</summary>
    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> predicate)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed && predicate(typed))
                return typed;
            if (FindDescendant(child, predicate) is { } found)
                return found;
        }

        return null;
    }
}
