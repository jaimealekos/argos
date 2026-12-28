using System.Windows;

namespace Argos.App.Shell;

/// <summary>
/// Reglas puras de colocación de la ventana principal. Todo se mide en píxeles físicos y el
/// factor de escala convierte los DIP del diseño (botones, tamaño por defecto y mínimo).
/// </summary>
internal static class WindowFit
{
    private const double ButtonsWidthDip = 138;
    private const double ButtonsHeightDip = 32;
    private const double ToleranceDip = 8;

    /// <summary>Zona de los botones de la barra de título, arriba a la derecha de la ventana.</summary>
    public static Rect ButtonsArea(Rect window, double scale)
    {
        double width = ButtonsWidthDip * scale;
        double height = ButtonsHeightDip * scale;
        return new Rect(window.Right - width, window.Top, width, height);
    }

    /// <summary>
    /// Indica si una colocación guardada se puede respetar: los botones caben en el área de
    /// trabajo de su monitor y la ventana no supera el área del suyo, con 8 DIP de tolerancia
    /// por lado para los bordes invisibles de Windows.
    /// </summary>
    public static bool IsControllable(Rect window, Rect windowWorkArea, Rect? buttonsWorkArea, double scale)
    {
        if (buttonsWorkArea is not { } buttonsArea)
            return false;

        double tolerance = ToleranceDip * scale;
        Rect buttons = ButtonsArea(window, scale);
        if (buttons.Left < buttonsArea.Left - tolerance ||
            buttons.Top < buttonsArea.Top - tolerance ||
            buttons.Right > buttonsArea.Right + tolerance ||
            buttons.Bottom > buttonsArea.Bottom + tolerance)
        {
            return false;
        }

        return window.Width <= windowWorkArea.Width + tolerance * 2 &&
               window.Height <= windowWorkArea.Height + tolerance * 2;
    }

    /// <summary>Colocación inicial: centrada en el área de trabajo y recortada a ella.</summary>
    public static Rect Initial(Rect workArea, Size defaultSizeDip, double scale)
    {
        double width = Math.Min(defaultSizeDip.Width * scale, workArea.Width);
        double height = Math.Min(defaultSizeDip.Height * scale, workArea.Height);
        return new Rect(
            workArea.Left + (workArea.Width - width) / 2,
            workArea.Top + (workArea.Height - height) / 2,
            width,
            height);
    }

    /// <summary>Tamaño mínimo en DIP, reducido si el área de trabajo del monitor es menor.</summary>
    public static Size MinSize(Size designMinDip, Rect workArea, double scale)
    {
        double width = Math.Min(designMinDip.Width, workArea.Width / scale);
        double height = Math.Min(designMinDip.Height, workArea.Height / scale);
        return new Size(width, height);
    }
}
