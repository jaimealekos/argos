using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Carga el árbol de recursos de la aplicación y los controles que llevan Storyboards en sus
/// plantillas. WPF exige que esos Storyboards sean congelables: un `DynamicResource`/`Binding`
/// dentro de un `To`/`From` lanza InvalidOperationException («no se puede inmovilizar este árbol de
/// escala de tiempo») y Argos.exe no arranca. Esta prueba reproduce esa carga.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class VisualResourcesTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public VisualResourcesTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task ApplicationResources_AndStyledControls_LoadWithoutStoryboardFreeze()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        _host.Run(() =>
        {
            Application app = _host.App;

            var panel = new StackPanel();
            foreach (string key in new[]
            {
                "Argos.Button.Primary", "Argos.Button.Danger", "Argos.Button.Secondary",
                "Argos.Button.Subtle", "Argos.Button.Icon", "Argos.Button.FieldClear",
            })
            {
                panel.Children.Add(new Button { Style = (Style)app.Resources[key], Content = "x" });
            }

            panel.Children.Add(new RadioButton { Style = (Style)app.Resources["Argos.Tab"], Content = "x" });
            panel.Children.Add(new ContentControl { Style = (Style)app.Resources["Argos.Chip"], Content = "chip" });
            panel.Children.Add(new SearchBox());
            panel.Children.Add(new Stars());
            panel.Children.Add(new Segmented());
            panel.Children.Add(new ColorGrid());

            var window = new Window
            {
                Content = panel,
                Width = 420,
                Height = 640,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            // La rejilla del navegador trae las plantillas de celda y de fila del árbol.
            var browser = new BrowserView(services);
            var browserHost = new Window
            {
                Content = browser,
                Width = 900,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            browserHost.Show();
            browserHost.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            browserHost.Close();
            window.Close();
        });

        services.CloseCollection();
    }
}
