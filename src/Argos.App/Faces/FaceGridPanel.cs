using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Argos.App.Faces;

/// <summary>
/// Panel virtualizante de la rejilla de caras: solo materializa las filas visibles más una de
/// margen y recicla los contenedores al desplazarse. Cada tarjeta ocupa <see cref="CellSize"/>
/// de ancho y 28 px más de alto para la barra de confianza (docs/DISENO.md §8.6).
/// </summary>
public class FaceGridPanel : VirtualizingPanel, IScrollInfo
{
    private const double Gap = 8;
    private const double CaptionHeight = 28;

    /// <summary>Lado del recorte de cara en píxeles lógicos.</summary>
    public static readonly DependencyProperty CellSizeProperty =
        DependencyProperty.Register(nameof(CellSize), typeof(double), typeof(FaceGridPanel),
            new FrameworkPropertyMetadata(128.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private Size _extent;
    private Size _viewport;
    private Point _offset;

    /// <summary>Informa del rango de elementos visibles para cargar sus recortes por lotes.</summary>
    internal Action<int, int>? VisibleRangeReporter { get; set; }

    /// <summary>Columnas de la última medida; las usa el teclado para moverse por la rejilla.</summary>
    internal int VisibleColumns { get; private set; } = 1;

    /// <summary>Filas que caben en la última medida; las usa RePág/AvPág.</summary>
    internal int VisibleRows { get; private set; } = 1;

    /// <summary>Crea el panel; la rejilla es solo vertical.</summary>
    public FaceGridPanel()
    {
        CanVerticallyScroll = true;
    }

    /// <summary>Lado del recorte de cara.</summary>
    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    private double CardHeight => CellSize + CaptionHeight;

    private double RowHeight => CardHeight + Gap;

    /// <inheritdoc />
    public bool CanHorizontallyScroll { get; set; }

    /// <inheritdoc />
    public bool CanVerticallyScroll { get; set; }

    /// <inheritdoc />
    public double ExtentWidth => _extent.Width;

    /// <inheritdoc />
    public double ExtentHeight => _extent.Height;

    /// <inheritdoc />
    public double ViewportWidth => _viewport.Width;

    /// <inheritdoc />
    public double ViewportHeight => _viewport.Height;

    /// <inheritdoc />
    public double HorizontalOffset => _offset.X;

    /// <inheritdoc />
    public double VerticalOffset => _offset.Y;

    /// <inheritdoc />
    public ScrollViewer? ScrollOwner { get; set; }

    /// <inheritdoc />
    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (ItemContainerGenerator is null)
            return;

        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Reset:
                ItemContainerGenerator.RemoveAll();
                if (InternalChildren.Count > 0)
                    RemoveInternalChildRange(0, InternalChildren.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
            case NotifyCollectionChangedAction.Move:
                if (args.ItemUICount > 0 && args.Position.Index >= 0)
                    RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
        }

        InvalidateMeasure();
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        var itemsControl = ItemsControl.GetItemsOwner(this);
        int itemCount = itemsControl?.Items.Count ?? 0;

        double width = double.IsInfinity(availableSize.Width)
            ? _viewport.Width > 0 ? _viewport.Width : CellSize
            : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height)
            ? _viewport.Height > 0 ? _viewport.Height : RowHeight
            : availableSize.Height;

        int columns = Math.Max(1, (int)Math.Floor((width + Gap) / (CellSize + Gap)));
        int rows = itemCount == 0 ? 0 : (int)Math.Ceiling((double)itemCount / columns);
        VisibleColumns = columns;
        VisibleRows = Math.Max(1, (int)Math.Floor(height / RowHeight));

        UpdateScrollInfo(new Size(width, rows * RowHeight), new Size(width, height));

        if (itemCount == 0)
        {
            CleanUpItems(0, -1);
            return new Size(width, height);
        }

        int firstRow = Math.Max(0, (int)Math.Floor(_offset.Y / RowHeight));
        int lastRow = (int)Math.Ceiling((_offset.Y + height) / RowHeight);
        int first = firstRow * columns;
        int last = Math.Min(itemCount - 1, (lastRow + 1) * columns - 1);

        Realize(first, last, columns);
        VisibleRangeReporter?.Invoke(first, last);
        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator generator = ItemContainerGenerator;
        if (generator is null)
            return finalSize;

        int columns = Math.Max(1, (int)Math.Floor((finalSize.Width + Gap) / (CellSize + Gap)));
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            int itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (itemIndex < 0)
                continue;

            int row = itemIndex / columns;
            int column = itemIndex % columns;
            double x = column * (CellSize + Gap) - _offset.X;
            double y = row * RowHeight - _offset.Y;
            child.Arrange(new Rect(x, y, CellSize, CardHeight));
        }

        return finalSize;
    }

    private void Realize(int first, int last, int columns)
    {
        IItemContainerGenerator generator = ItemContainerGenerator;
        if (generator is null)
            return;

        CleanUpItems(first, last);

        GeneratorPosition startPosition = generator.GeneratorPositionFromIndex(first);
        int childIndex = startPosition.Offset == 0 ? startPosition.Index : startPosition.Index + 1;
        using (generator.StartAt(startPosition, GeneratorDirection.Forward, true))
        {
            for (int itemIndex = first; itemIndex <= last; itemIndex++, childIndex++)
            {
                UIElement child = (UIElement)generator.GenerateNext(out bool isNewlyRealized);
                if (isNewlyRealized)
                {
                    if (childIndex >= InternalChildren.Count)
                        AddInternalChild(child);
                    else
                        InsertInternalChild(childIndex, child);
                    generator.PrepareItemContainer(child);
                }

                child.Measure(new Size(CellSize, CardHeight));
            }
        }
    }

    private void CleanUpItems(int first, int last)
    {
        UIElementCollection children = InternalChildren;
        IItemContainerGenerator generator = ItemContainerGenerator;
        if (generator is null)
            return;

        for (int i = children.Count - 1; i >= 0; i--)
        {
            var position = new GeneratorPosition(i, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(position);
            if (itemIndex < first || itemIndex > last)
            {
                generator.Remove(position, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    private void UpdateScrollInfo(Size extent, Size viewport)
    {
        bool changed = extent != _extent || viewport != _viewport;
        _extent = extent;
        _viewport = viewport;
        _offset.X = Math.Clamp(_offset.X, 0, Math.Max(0, extent.Width - viewport.Width));
        _offset.Y = Math.Clamp(_offset.Y, 0, Math.Max(0, extent.Height - viewport.Height));
        if (changed)
            ScrollOwner?.InvalidateScrollInfo();
    }

    /// <inheritdoc />
    public void SetHorizontalOffset(double offset)
    {
        _offset.X = Math.Clamp(offset, 0, Math.Max(0, _extent.Width - _viewport.Width));
        InvalidateMeasure();
    }

    /// <inheritdoc />
    public void SetVerticalOffset(double offset)
    {
        _offset.Y = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        InvalidateMeasure();
    }

    /// <inheritdoc />
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is DependencyObject node)
        {
            DependencyObject? current = node;
            while (current is not null)
            {
                if (current is UIElement element && InternalChildren.Contains(element))
                    break;
                current = VisualTreeHelper.GetParent(current);
            }

            if (current is UIElement container)
            {
                IItemContainerGenerator generator = ItemContainerGenerator;
                int childIndex = InternalChildren.IndexOf(container);
                if (generator is not null && childIndex >= 0)
                {
                    int index = generator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0));
                    if (index >= 0)
                        BringIntoView(index);
                }
            }
        }

        return rectangle;
    }

    /// <summary>Desplaza el panel para que quede visible el elemento indicado.</summary>
    internal void BringIntoView(int itemIndex)
    {
        if (itemIndex < 0 || VisibleColumns <= 0)
            return;

        int row = itemIndex / VisibleColumns;
        double top = row * RowHeight;
        double bottom = top + RowHeight;
        if (top < _offset.Y)
            SetVerticalOffset(top);
        else if (bottom > _offset.Y + _viewport.Height)
            SetVerticalOffset(bottom - _viewport.Height);
    }

    /// <inheritdoc />
    public void LineUp() => SetVerticalOffset(_offset.Y - RowHeight);

    /// <inheritdoc />
    public void LineDown() => SetVerticalOffset(_offset.Y + RowHeight);

    /// <inheritdoc />
    public void LineLeft() => SetHorizontalOffset(_offset.X - CellSize);

    /// <inheritdoc />
    public void LineRight() => SetHorizontalOffset(_offset.X + CellSize);

    /// <inheritdoc />
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);

    /// <inheritdoc />
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);

    /// <inheritdoc />
    public void PageLeft() => SetHorizontalOffset(_offset.X - _viewport.Width);

    /// <inheritdoc />
    public void PageRight() => SetHorizontalOffset(_offset.X + _viewport.Width);

    /// <inheritdoc />
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - RowHeight);

    /// <inheritdoc />
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + RowHeight);

    /// <inheritdoc />
    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - CellSize);

    /// <inheritdoc />
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + CellSize);
}
