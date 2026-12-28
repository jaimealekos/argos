using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;

namespace Argos.App.Shell;

/// <summary>
/// «Acerca de»: un velo sobre la ventana principal con el logotipo en grande y los créditos en una
/// tira de película. Es una ventana y no una capa para quedar por encima de Negativos (WebView2).
/// </summary>
public partial class AboutWindow : Window
{
    /// <summary>Crea la ventana; con <paramref name="owner"/>, la cubre entera.</summary>
    public AboutWindow(Window? owner)
    {
        InitializeComponent();
        DataContext = this;
        if (owner is not null)
            Cover(owner);
        Loaded += (_, _) =>
        {
            CloseButton.Focus();
            Mark.Play();
        };
    }

    /// <summary>Nombre y versión, leída del programa.</summary>
    public string NameAndVersion { get; } = $"Argos {ProgramInfo.Version}";

    /// <summary>Enlace al repositorio, abierto ya en el README; en pantalla va sin «#readme».</summary>
    public Uri RepositoryUri { get; } = new(ProgramInfo.RepositoryUrl + "#readme");

    private void Cover(Window owner)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (owner.Content is not FrameworkElement content || PresentationSource.FromVisual(content) is not { } source)
            return;

        // El área de contenido, sin la barra de título de Windows, en unidades de WPF.
        Point origin = source.CompositionTarget.TransformFromDevice.Transform(content.PointToScreen(new Point()));
        Left = origin.X;
        Top = origin.Y;
        Width = content.ActualWidth;
        Height = content.ActualHeight;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        Close();
    }

    private void OnVeilClick(object sender, MouseButtonEventArgs e) => Close();

    private void OnPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnHeroMouseEnter(object sender, MouseEventArgs e) => Mark.Play();

    private void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using Process? browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, $"No se pudo abrir el navegador: {ex.Message}\nLa dirección es {e.Uri.AbsoluteUri}",
                "Argos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
