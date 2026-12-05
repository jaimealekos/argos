using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Browser;

/// <summary>
/// Reparte la cabecera de la vista previa (docs/DISENO.md §14.5, tarea 40): coloca el título, la
/// fecha y el enlace a la carpeta seguidos y alineados a la izquierda. La fecha nunca se recorta;
/// con poco ancho se recorta primero el nombre de la carpeta y, si aún no cabe, el título. El
/// espacio sobrante queda a la derecha, antes de los botones.
/// </summary>
public sealed class PreviewHeaderPanel : Panel
{
    private double _titleNatural;
    private double _dateNatural;
    private double _folderNatural;

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        _titleNatural = NaturalWidth(ChildAt(0));
        _dateNatural = NaturalWidth(ChildAt(1));
        _folderNatural = NaturalWidth(ChildAt(2));

        (double title, double folder) = Allocate(availableSize.Width);
        ChildAt(0)?.Measure(new Size(title, availableSize.Height));
        ChildAt(1)?.Measure(new Size(_dateNatural, availableSize.Height));
        ChildAt(2)?.Measure(new Size(folder, availableSize.Height));

        double height = Math.Max(DesiredHeight(ChildAt(0)),
            Math.Max(DesiredHeight(ChildAt(1)), DesiredHeight(ChildAt(2))));
        double width = double.IsInfinity(availableSize.Width)
            ? _titleNatural + _dateNatural + _folderNatural
            : Math.Max(availableSize.Width, 0);
        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        (double title, double folder) = Allocate(finalSize.Width);
        double x = 0;

        ArrangeAt(ChildAt(0), title, ref x, finalSize.Height);
        ArrangeAt(ChildAt(1), _dateNatural, ref x, finalSize.Height);
        ArrangeAt(ChildAt(2), folder, ref x, finalSize.Height);
        return finalSize;
    }

    /// <summary>
    /// Reparte el ancho entre el título (hijo 0) y la carpeta (hijo 2). La fecha (hijo 1) conserva
    /// su ancho natural; la carpeta dispone de lo que deje el título y, si no cabe, se recorta antes
    /// que él.
    /// </summary>
    private (double Title, double Folder) Allocate(double available)
    {
        if (double.IsInfinity(available))
            return (_titleNatural, _folderNatural);

        double folder = Math.Min(_folderNatural, Math.Max(0, available - _dateNatural - _titleNatural));
        double title = Math.Min(_titleNatural, Math.Max(0, available - _dateNatural - folder));
        return (title, folder);
    }

    private UIElement? ChildAt(int index) => index < Children.Count ? Children[index] : null;

    private static double NaturalWidth(UIElement? element)
    {
        if (element is null || element.Visibility == Visibility.Collapsed)
            return 0;

        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    private static double DesiredHeight(UIElement? element) =>
        element is null || element.Visibility == Visibility.Collapsed ? 0 : element.DesiredSize.Height;

    private static void ArrangeAt(UIElement? element, double width, ref double x, double height)
    {
        if (element is null || element.Visibility == Visibility.Collapsed)
            return;

        element.Arrange(new Rect(x, 0, width, height));
        x += width;
    }
}
