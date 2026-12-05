namespace Argos.App.Browser;

/// <summary>Selección y foco de la rejilla de miniaturas (parte de <see cref="PhotoGridViewModel"/>).</summary>
public partial class PhotoGridViewModel
{
    /// <summary>Identificadores de las fotos seleccionadas (o la actual si no hay selección).</summary>
    public IReadOnlyList<long> EffectiveIds()
    {
        if (Selection.Count > 0)
            return Selection.Select(cell => cell.PhotoId).ToArray();
        return Current is { } cell ? new[] { cell.PhotoId } : Array.Empty<long>();
    }

    /// <summary>Posición de una celda en el resultado actual, o -1 si no está.</summary>
    internal int IndexOf(PhotoCell? cell) => cell is null ? -1 : _cells.IndexOf(cell);

    /// <summary>Posición de un elemento en el flujo de la rejilla (fotos y lomos), o -1.</summary>
    internal int IndexOfItem(GridItem? item) => item is null ? -1 : _items.IndexOf(item);

    /// <summary>Selecciona solo esta celda.</summary>
    public void SelectSingle(PhotoCell cell)
    {
        ClearSelectionCore();
        cell.IsSelected = true;
        Selection.Add(cell);
        Current = cell;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Añade o quita esta celda de la selección.</summary>
    public void ToggleSelection(PhotoCell cell)
    {
        if (Selection.Remove(cell))
        {
            cell.IsSelected = false;
        }
        else
        {
            cell.IsSelected = true;
            Selection.Add(cell);
        }

        Current = cell;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Amplía la selección desde la actual hasta esta celda.</summary>
    public void ExtendSelection(PhotoCell cell)
    {
        int from = Current is { } current ? _cells.IndexOf(current) : 0;
        int to = _cells.IndexOf(cell);
        if (from < 0 || to < 0)
            return;

        ClearSelectionCore();
        int start = Math.Min(from, to);
        int end = Math.Max(from, to);
        for (int i = start; i <= end; i++)
        {
            _cells[i].IsSelected = true;
            Selection.Add(_cells[i]);
        }

        Current = cell;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selecciona todas las celdas de una vez.</summary>
    public void SelectAll()
    {
        if (_cells.Count == 0)
            return;

        ClearSelectionCore();
        foreach (PhotoCell item in _cells)
        {
            item.IsSelected = true;
            Selection.Add(item);
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selecciona de una vez el conjunto indicado (rectángulo de selección).</summary>
    public void SelectMany(IReadOnlyList<PhotoCell> cells)
    {
        ClearSelectionCore();
        foreach (PhotoCell cell in cells)
        {
            cell.IsSelected = true;
            Selection.Add(cell);
        }

        if (cells.Count > 0)
            Current = cells[0];
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Vacía la selección.</summary>
    public void ClearSelection()
    {
        if (Selection.Count == 0 && _cells.All(cell => !cell.IsSelected))
            return;

        ClearSelectionCore();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Deja pedida la foto que debe quedar seleccionada en la próxima recarga de la rejilla (la
    /// aplica <see cref="ApplyAsync"/>); la usa el historial para restaurar la selección.
    /// </summary>
    public void SelectWhenLoaded(long photoId) => _pendingCurrent = photoId;

    /// <summary>
    /// Mueve el foco <paramref name="delta"/> fotos, seleccionando si <paramref name="extend"/>; los
    /// lomos de año se saltan (docs/DISENO.md §14.3.2), de modo que ← → pasan de la última foto de
    /// un año a la primera del siguiente sin detenerse en el lomo.
    /// </summary>
    public void MoveCurrent(int delta, bool extend)
    {
        if (_cells.Count == 0 || delta == 0)
            return;

        int index = Current is { } current ? _items.IndexOf(current) : -1;
        int step = Math.Sign(delta);
        int remaining = Math.Abs(delta);
        PhotoCell? target = Current;
        while (remaining > 0)
        {
            index += step;
            if (index < 0 || index >= _items.Count)
                break;
            if (_items[index] is PhotoCell photo)
            {
                target = photo;
                remaining--;
            }
        }

        if (target is null)
            return;

        if (extend)
            ExtendSelection(target);
        else
            SelectSingle(target);
    }

    /// <summary>Mueve el foco a la posición indicada, seleccionando si <paramref name="extend"/>.</summary>
    public void MoveCurrentTo(int index, bool extend)
    {
        if (_cells.Count == 0)
            return;

        int target = Math.Clamp(index, 0, _cells.Count - 1);
        PhotoCell cell = _cells[target];
        if (extend)
            ExtendSelection(cell);
        else
            SelectSingle(cell);
    }

    private void ClearSelectionCore()
    {
        foreach (PhotoCell item in _cells)
            item.IsSelected = false;
        Selection.Clear();
    }
}
