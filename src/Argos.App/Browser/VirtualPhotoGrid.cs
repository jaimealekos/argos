using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Argos.App.Browser;

/// <summary>
/// Panel virtualizante propio de la rejilla de miniaturas: solo materializa las filas visibles
/// más una de margen y recicla los contenedores al desplazarse. Flujo justificado a la izquierda
/// con celdas de lado <see cref="CellSize"/> y lomos de año de ancho propio
/// (<see cref="GridItem.FlowWidth"/>); la separación la fija el tamaño, según docs/DISENO.md
/// §8.2.3 y §14.3.2. Un lomo nunca se queda solo al final de una fila: si él y la foto que le
/// sigue no caben juntos, los dos bajan a la fila siguiente.
/// </summary>
public class VirtualPhotoGrid : VirtualizingPanel, IScrollInfo
{
    /// <summary>Lado de la celda en píxeles lógicos.</summary>
    public static readonly DependencyProperty CellSizeProperty =
        DependencyProperty.Register(nameof(CellSize), typeof(double), typeof(VirtualPhotoGrid),
            new FrameworkPropertyMetadata(DefaultCellSize, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private const double DefaultCellSize = 160;
    private const double SmallCell = 96;
    private const double MediumCell = 200;
    private const double SmallGap = 4;
    private const double MediumGap = 8;
    private const double LargeGap = 12;

    /// <summary>Filas de margen que se mantienen materializadas para reciclar contenedores.</summary>
    private const int CacheRows = 1;

    /// <summary>Tolerancia al decidir si una fila admite un elemento más (evita saltos por redondeo).</summary>
    private const double FitEpsilon = 0.5;

    private Size _extent;
    private Size _viewport;
    private Point _offset;

    // Reparto por filas: fila y x de cada elemento y el índice del primero de cada fila.
    private int[] _itemRow = Array.Empty<int>();
    private double[] _itemX = Array.Empty<double>();
    private int[] _rowStart = new int[] { 0 };
    private int _rowCount;
    private int _layoutItemCount = -1;
    private double _layoutWidth = -1;
    private double _layoutCellSize = -1;

    /// <summary>Informa del rango de elementos visibles para cargar sus atributos por lotes.</summary>
    internal Action<int, int>? VisibleRangeReporter { get; set; }

    /// <summary>Columnas estimadas de la última medida; las usa el teclado para RePág/AvPág.</summary>
    internal int VisibleColumns { get; private set; } = 1;

    /// <summary>Filas que caben en la última medida; las usa RePág/AvPág.</summary>
    internal int VisibleRows { get; private set; } = 1;

    /// <summary>Crea el panel; la rejilla es solo vertical.</summary>
    public VirtualPhotoGrid()
    {
        CanVerticallyScroll = true;
    }

    /// <summary>Lado de la celda; lo fija el deslizador de tamaño.</summary>
    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    /// <summary>Separación entre celdas según el tamaño (docs/DISENO.md §8.2.3).</summary>
    private double Gap => CellSize <= SmallCell ? SmallGap : CellSize <= MediumCell ? MediumGap : LargeGap;

    private double RowHeight => CellSize + Gap;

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

    /// <summary>
    /// Desmaterializa los contenedores al cambiar la colección: los índices cambian y el panel
    /// debe volver a medir y a generar solo las filas visibles.
    /// </summary>
    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);

        // El reparto por filas depende de los elementos: un Reset/Replace con el mismo número deja
        // posiciones viejas en la caché, así que se invalida siempre.
        _layoutItemCount = -1;

        // Siempre: si el generador aún no está listo, la medida siguiente debe volver a realizarse
        // (antes se salía sin invalidar y la primera carga podía quedarse sin celdas).
        InvalidateMeasure();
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
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        // WPF no conecta el generador de contenedores al panel hasta que se crea la colección de
        // hijos; sin este acceso, la primera carpeta abierta podía quedarse sin celdas.
        _ = InternalChildren;

        IList? items = ItemsControl.GetItemsOwner(this)?.Items;
        int itemCount = items?.Count ?? 0;

        double width = double.IsInfinity(availableSize.Width)
            ? _viewport.Width > 0 ? _viewport.Width : CellSize
            : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height)
            ? _viewport.Height > 0 ? _viewport.Height : RowHeight
            : availableSize.Height;

        EnsureLayout(items, itemCount, width);
        VisibleColumns = Math.Max(1, (int)Math.Floor((width + Gap) / (CellSize + Gap)));
        VisibleRows = Math.Max(1, (int)Math.Floor(height / RowHeight));

        UpdateScrollInfo(new Size(width, _rowCount * RowHeight), new Size(width, height));

        if (itemCount == 0)
        {
            CleanUpItems(0, -1);
            return new Size(width, height);
        }

        int firstRow = Math.Max(0, (int)Math.Floor(_offset.Y / RowHeight));
        int lastRow = Math.Min(_rowCount - 1, (int)Math.Ceiling((_offset.Y + height) / RowHeight));
        int firstCached = Math.Max(0, firstRow - CacheRows);
        int lastCached = Math.Min(_rowCount - 1, lastRow + CacheRows);
        int first = _rowStart[firstCached];
        int last = _rowStart[lastCached + 1] - 1;

        Realize(items, first, last);
        VisibleRangeReporter?.Invoke(first, last);
        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator generator = ItemContainerGenerator;
        if (generator is null)
            return finalSize;

        IList? items = ItemsControl.GetItemsOwner(this)?.Items;
        EnsureLayout(items, items?.Count ?? 0, finalSize.Width);

        for (int i = 0; i < InternalChildren.Count; i++)
        {
            UIElement child = InternalChildren[i];
            int itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (itemIndex < 0 || itemIndex >= _itemRow.Length)
                continue;

            double x = _itemX[itemIndex] - _offset.X;
            double y = (_itemRow[itemIndex] * RowHeight) - _offset.Y;
            child.Arrange(new Rect(x, y, FlowWidthOf(items, itemIndex), CellSize));
        }

        return finalSize;
    }

    private void Realize(IList? items, int first, int last)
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

                child.Measure(new Size(FlowWidthOf(items, itemIndex), CellSize));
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

    /// <summary>
    /// Reparte elementos en filas justificadas a la izquierda con anchos variables (fotos y lomos).
    /// El reparto solo se recalcula si cambian el número de elementos, el ancho o el tamaño de celda.
    /// </summary>
    private void EnsureLayout(IList? items, int itemCount, double width)
    {
        if (items is null)
        {
            _rowCount = 0;
            _rowStart = new[] { 0 };
            return;
        }

        if (itemCount == 0)
        {
            _layoutItemCount = 0;
            _layoutWidth = width;
            _layoutCellSize = CellSize;
            _itemRow = Array.Empty<int>();
            _itemX = Array.Empty<double>();
            _rowStart = new[] { 0 };
            _rowCount = 0;
            return;
        }

        if (itemCount == _layoutItemCount
            && Math.Abs(width - _layoutWidth) < 0.01
            && Math.Abs(CellSize - _layoutCellSize) < 0.01
            && _itemRow.Length == itemCount)
            return;

        _layoutItemCount = itemCount;
        _layoutWidth = width;
        _layoutCellSize = CellSize;

        _itemRow = new int[itemCount];
        _itemX = new double[itemCount];
        var rowStart = new List<int> { 0 };

        int row = 0;
        double x = 0;
        bool firstInRow = true;
        for (int index = 0; index < itemCount; index++)
        {
            double w = FlowWidthOf(items, index);
            if (!firstInRow)
            {
                double required = Gap + w;
                if (IsSpine(items[index]) && index + 1 < itemCount)
                {
                    // El lomo no se queda solo: se exige sitio para él, los lomos que le siguen
                    // (año y mes) y la primera foto que encabezan.
                    for (int probe = index + 1; probe < itemCount; probe++)
                    {
                        required += Gap + FlowWidthOf(items, probe);
                        if (!IsSpine(items[probe]))
                            break;
                    }
                }

                if (x + required > width + FitEpsilon)
                {
                    row++;
                    x = 0;
                    firstInRow = true;
                    rowStart.Add(index);
                }
            }

            if (firstInRow)
            {
                _itemX[index] = 0;
                x = w;
                firstInRow = false;
            }
            else
            {
                _itemX[index] = x + Gap;
                x += Gap + w;
            }

            _itemRow[index] = row;
        }

        rowStart.Add(itemCount);
        _rowStart = rowStart.ToArray();
        _rowCount = row + 1;
    }

    private double FlowWidthOf(IList? items, int index)
    {
        if (items is not null && index >= 0 && index < items.Count && items[index] is GridItem grid)
            return grid.FlowWidth(CellSize);
        return CellSize;
    }

    /// <summary>Lomo de año o de mes: no puede quedarse solo al final de una fila.</summary>
    private static bool IsSpine(object? item) => item is YearSpineCell or MonthSpineCell;

    /// <summary>Fila del reparto en la que quedó un elemento; -1 si no está.</summary>
    internal int LayoutRowOf(int itemIndex) =>
        itemIndex >= 0 && itemIndex < _itemRow.Length ? _itemRow[itemIndex] : -1;

    /// <summary>Número de filas del último reparto.</summary>
    internal int LayoutRowCount => _rowCount;

    /// <summary>
    /// Elemento de la fila vecina (arriba o abajo) cuyo centro queda más cerca en horizontal; los
    /// lomos no se eligen (docs/DISENO.md §14.3.2). Si la fila no tiene fotos, devuelve el actual.
    /// </summary>
    internal int RowNeighbor(int itemIndex, int direction)
    {
        IList? items = ItemsControl.GetItemsOwner(this)?.Items;
        if (items is null || itemIndex < 0 || itemIndex >= items.Count)
            return itemIndex;

        EnsureLayout(items, items.Count, _viewport.Width > 0 ? _viewport.Width : CellSize);
        int row = _itemRow[itemIndex] + direction;
        if (row < 0 || row >= _rowCount)
            return itemIndex;

        int first = _rowStart[row];
        int last = _rowStart[row + 1] - 1;
        double center = _itemX[itemIndex] + (FlowWidthOf(items, itemIndex) / 2);
        int best = -1;
        double bestDistance = double.MaxValue;
        for (int index = first; index <= last; index++)
        {
            if (items[index] is not PhotoCell)
                continue;

            double candidateCenter = _itemX[index] + (FlowWidthOf(items, index) / 2);
            double distance = Math.Abs(candidateCenter - center);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best >= 0 ? best : itemIndex;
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
        ScrollOwner?.InvalidateScrollInfo();
    }

    /// <inheritdoc />
    public void SetVerticalOffset(double offset)
    {
        _offset.Y = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    /// <summary>Desplaza la vista para que el elemento indicado quede visible (teclado).</summary>
    internal void ScrollToIndex(int index)
    {
        if (index < 0)
            return;

        IList? items = ItemsControl.GetItemsOwner(this)?.Items;
        if (items is null || index >= items.Count)
            return;

        EnsureLayout(items, items.Count, _viewport.Width > 0 ? _viewport.Width : CellSize);
        double top = _itemRow[index] * RowHeight;
        double left = _itemX[index];
        double w = FlowWidthOf(items, index);

        if (top < _offset.Y)
            SetVerticalOffset(top);
        else if (top + CellSize > _offset.Y + _viewport.Height)
            SetVerticalOffset(top + CellSize - _viewport.Height);

        if (left < _offset.X)
            SetHorizontalOffset(left);
        else if (left + w > _offset.X + _viewport.Width)
            SetHorizontalOffset(left + w - _viewport.Width);
    }

    /// <inheritdoc />
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        if (visual is not DependencyObject target)
            return rectangle;

        int childIndex = InternalChildren.IndexOf(target as UIElement);
        if (childIndex < 0 || ItemContainerGenerator is null)
            return rectangle;

        int index = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(childIndex, 0));
        if (index < 0)
            return rectangle;

        IList? items = ItemsControl.GetItemsOwner(this)?.Items;
        if (items is null || index >= items.Count)
            return rectangle;

        EnsureLayout(items, items.Count, _viewport.Width > 0 ? _viewport.Width : CellSize);
        double x = _itemX[index];
        double y = _itemRow[index] * RowHeight;
        double w = FlowWidthOf(items, index);

        if (x < _offset.X)
            SetHorizontalOffset(x);
        else if (x + w > _offset.X + _viewport.Width)
            SetHorizontalOffset(x + w - _viewport.Width);

        if (y < _offset.Y)
            SetVerticalOffset(y);
        else if (y + CellSize > _offset.Y + _viewport.Height)
            SetVerticalOffset(y + CellSize - _viewport.Height);

        return new Rect(x - _offset.X, y - _offset.Y, w, CellSize);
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
