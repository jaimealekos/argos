using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Argos.App.Shell;

/// <summary>
/// Caja con el logotipo y el nombre. Es una única pieza que la ventana principal coloca en Inicio o
/// arriba de la columna izquierda de la pantalla.
/// </summary>
public partial class BrandBox : UserControl
{
    /// <summary>Crea la caja con el logotipo en reposo.</summary>
    public BrandBox() => InitializeComponent();

    /// <summary>Quita o pone el filete de debajo; en Inicio ya lo pone la barra superior.</summary>
    internal void ShowRule(bool visible) => Rule.BorderThickness = new Thickness(0, 0, 0, visible ? 1 : 0);

    private void OnClick(object sender, RoutedEventArgs e) => new AboutWindow(Window.GetWindow(this)).ShowDialog();

    private void OnMouseEnter(object sender, MouseEventArgs e) => Mark.Play();

    private void OnKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            Mark.Play();
    }
}
