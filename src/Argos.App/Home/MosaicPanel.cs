using System.Windows;
using System.Windows.Controls;

namespace Argos.App.Home;

/// <summary>
/// Mosaico de la tarjeta de colección (docs/DISENO.md §8.1): reparte las portadas disponibles en
/// lugar de dejar huecos — 1 ocupa todo, 2 en mitades, 3 en una grande y dos pequeñas, 4 o más en
/// una cuadrícula 2×2, con una separación de 2 px.
/// </summary>
public sealed class MosaicPanel : Panel
{
    /// <summary>Separación entre portadas.</summary>
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(MosaicPanel),
        new FrameworkPropertyMetadata(2.0,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Crea el panel.</summary>
    public MosaicPanel()
    {
        ClipToBounds = true;
    }

    /// <summary>Separación entre portadas.</summary>
    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        Size child = new(
            double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        foreach (UIElement element in Children)
            element.Measure(child);
        return availableSize;
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = Children.Count;
        if (count == 0)
            return finalSize;

        double half = Gap / 2;
        Rect[] cells = count switch
        {
            1 => new[] { Full(finalSize) },
            2 => new[]
            {
                new Rect(0, 0, finalSize.Width / 2, finalSize.Height),
                new Rect(finalSize.Width / 2, 0, finalSize.Width / 2, finalSize.Height),
            },
            3 => new[]
            {
                new Rect(0, 0, finalSize.Width / 2, finalSize.Height),
                new Rect(finalSize.Width / 2, 0, finalSize.Width / 2, finalSize.Height / 2),
                new Rect(finalSize.Width / 2, finalSize.Height / 2, finalSize.Width / 2, finalSize.Height / 2),
            },
            _ => Quadrants(finalSize),
        };

        for (int index = 0; index < count && index < cells.Length; index++)
        {
            Rect cell = cells[index];
            var rect = new Rect(
                cell.X + half, cell.Y + half,
                Math.Max(0, cell.Width - Gap), Math.Max(0, cell.Height - Gap));
            Children[index].Arrange(rect);
        }

        return finalSize;
    }

    private static Rect Full(Size size) => new(0, 0, size.Width, size.Height);

    private static Rect[] Quadrants(Size size)
    {
        double width = size.Width / 2;
        double height = size.Height / 2;
        return new[]
        {
            new Rect(0, 0, width, height),
            new Rect(width, 0, width, height),
            new Rect(0, height, width, height),
            new Rect(width, height, width, height),
        };
    }
}
