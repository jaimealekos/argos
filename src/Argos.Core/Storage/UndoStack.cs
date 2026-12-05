namespace Argos.Core.Storage;

/// <summary>Pila en memoria de ediciones del usuario con deshacer y rehacer.</summary>
public sealed class UndoStack
{
    private const int MaxSteps = 500;

    private sealed record Entry(string Description, Action Undo, Action Redo);

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();

    /// <summary>
    /// Grupo abierto en cada hilo (tarea 152): unir notas deja el grupo abierto mientras ffmpeg
    /// trabaja en segundo plano, y las ediciones de la interfaz en ese rato no deben caer dentro
    /// ni impedir deshacer.
    /// </summary>
    private sealed class OpenGroup
    {
        public int Depth;
        public required string Description;
        public List<Entry> Entries { get; } = new();
    }

    private readonly ThreadLocal<OpenGroup?> _group = new();

    /// <summary>Hay pasos que deshacer.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Hay pasos que rehacer.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Descripción del paso que deshacer, o null.</summary>
    public string? UndoDescription => _undo.Count > 0 ? _undo[^1].Description : null;

    /// <summary>Descripción del paso que rehacer, o null.</summary>
    public string? RedoDescription => _redo.Count > 0 ? _redo[^1].Description : null;

    /// <summary>Se dispara cuando cambia el contenido de las pilas.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Envuelve la ejecución de un paso de deshacer/rehacer. El almacén lo fija
    /// para que un grupo entero se aplique en una sola transacción.
    /// </summary>
    internal Action<Action>? TransactionRunner { get; set; }

    /// <summary>Deshace el último paso.</summary>
    public void Undo()
    {
        if (_undo.Count == 0)
            return;
        if (_group.Value is not null)
            throw new InvalidOperationException("No se puede deshacer mientras hay un grupo abierto.");

        Entry entry = _undo[^1];
        Run(entry.Undo);
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(entry);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rehace el último paso deshecho.</summary>
    public void Redo()
    {
        if (_redo.Count == 0)
            return;
        if (_group.Value is not null)
            throw new InvalidOperationException("No se puede rehacer mientras hay un grupo abierto.");

        Entry entry = _redo[^1];
        Run(entry.Redo);
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(entry);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Agrupa las ediciones posteriores en un solo paso de deshacer.</summary>
    public IDisposable BeginGroup(string description)
    {
        OpenGroup group = _group.Value ??= new OpenGroup { Description = description };
        group.Depth++;
        return new GroupScope(this);
    }

    /// <summary>Registra un paso nuevo; vacía la pila de rehacer. Uso interno del almacén.</summary>
    internal void Push(string description, Action undo, Action redo)
    {
        var entry = new Entry(description, undo, redo);
        if (_group.Value is { } group)
        {
            group.Entries.Add(entry);
            return;
        }

        AddToUndo(entry);
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void AddToUndo(Entry entry)
    {
        _undo.Add(entry);
        if (_undo.Count > MaxSteps)
            _undo.RemoveAt(0);
    }

    private void Run(Action action)
    {
        if (TransactionRunner is null)
            action();
        else
            TransactionRunner(action);
    }

    private void CloseGroup()
    {
        OpenGroup open = _group.Value
            ?? throw new InvalidOperationException("Se cerró un grupo de deshacer desde otro hilo.");
        open.Depth--;
        if (open.Depth > 0)
            return;

        _group.Value = null;
        List<Entry> entries = open.Entries;
        if (entries.Count == 0)
            return;

        Entry group = new(
            open.Description,
            () =>
            {
                for (int i = entries.Count - 1; i >= 0; i--)
                    entries[i].Undo();
            },
            () =>
            {
                foreach (Entry entry in entries)
                    entry.Redo();
            });

        // El grupo puede cerrarse en un hilo de fondo: la pila es de todos, bajo el cerrojo del catálogo.
        lock (CatalogGate.Lock)
        {
            AddToUndo(group);
            _redo.Clear();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class GroupScope : IDisposable
    {
        private UndoStack? _owner;

        public GroupScope(UndoStack owner) => _owner = owner;

        public void Dispose()
        {
            UndoStack? owner = _owner;
            _owner = null;
            owner?.CloseGroup();
        }
    }
}
