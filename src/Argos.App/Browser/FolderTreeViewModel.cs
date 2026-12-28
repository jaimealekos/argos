using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Argos.App.Negatives;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Scanning;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// Árbol de carpetas de la colección. Conserva la expansión y la selección al recargar (tras un
/// escaneo) identificándolas por ruta relativa, y no vuelve a avisar si la selección no cambia.
/// </summary>
public partial class FolderTreeViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private readonly NegativesService? _negatives;
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FolderNode> _watched = new();
    private readonly List<FolderNode> _selection = new();
    private FolderNode? _anchor;
    private string? _selectedPath;
    private string _announcedKey = string.Empty;
    private bool _syncingSelection;

    /// <summary>Crea el árbol sobre el estado compartido y lo carga.</summary>
    public FolderTreeViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Root = new FolderNode(0, string.Empty, "Toda la colección", 0) { IsExpanded = true };
        Root.PropertyChanged += OnRootPropertyChanged;
        Nodes = new[] { Root };
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (services.Negatives is { } negatives)
        {
            _negatives = negatives;
            negatives.Changed += OnNegativesChanged;
        }
        ApplySnapshot(BuildSnapshot());
    }

    private void OnNegativesChanged(object? sender, EventArgs e) => Reload();

    /// <summary>Deja de escuchar los carretes al descargar el árbol.</summary>
    public void Dispose()
    {
        if (_negatives is not null)
            _negatives.Changed -= OnNegativesChanged;
    }

    /// <summary>
    /// Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas), en cuyo caso la
    /// recarga se hace en el hilo que llama para no competir con la base. Inyectable en pruebas.
    /// </summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>Raíz «Toda la colección».</summary>
    public FolderNode Root { get; }

    /// <summary>
    /// Filas de primer nivel del árbol: solo la raíz, de la que cuelgan las carpetas. La raíz es una
    /// fila más del mismo control.
    /// </summary>
    public IReadOnlyList<FolderNode> Nodes { get; }

    /// <summary>
    /// Fila principal de la selección: la última tocada. La rejilla usa <see cref="Selection"/>; esta
    /// fila es la que sale en la cabecera y la que se asigna al seleccionar una sola.
    /// </summary>
    [ObservableProperty]
    private FolderNode? selected;

    /// <summary>Fila con el foco de teclado (Ctrl+flechas mueve solo esto).</summary>
    [ObservableProperty]
    private FolderNode? focused;

    /// <summary>
    /// Filas seleccionadas (una o varias). El estado vive aquí, no en el `TreeViewItem`, porque el
    /// árbol de WPF no trae multiselección.
    /// </summary>
    public IReadOnlyList<FolderNode> Selection => _selection;

    /// <summary>
    /// Título de la cabecera del contenido: la carpeta elegida o, con varias, «N carpetas · M fotos».
    /// </summary>
    [ObservableProperty]
    private string headerTitle = "Toda la colección";

    /// <summary>Se dispara cuando cambia la fila seleccionada.</summary>
    public event EventHandler? SelectedChanged;

    /// <summary>La vista pide abrir el panel de análisis con esta carpeta como ámbito.</summary>
    public event EventHandler<FolderNode>? AnalyzeRequested;

    /// <summary>Cambió la nota, el lugar o la portada de una carpeta.</summary>
    public event EventHandler? FolderChanged;

    partial void OnSelectedChanged(FolderNode? value)
    {
        // Las operaciones de selección múltiple fijan la fila principal por dentro: ya han montado
        // la selección y el estado del nodo, así que aquí no se reinterpreta como selección única.
        if (_syncingSelection)
            return;

        _selection.Clear();
        _selection.Add(value ?? Root);
        _anchor = value ?? Root;
        _selectedPath = (value ?? Root).RelPath;
        MarkSelection();
        AnnounceSelectionChanged();
    }

    /// <summary>
    /// Marca en las filas la selección actual (una o varias). Al vivir en el nodo, el `DataTrigger`
    /// de la plantilla pinta cada fila seleccionada sin depender de `TreeViewItem.IsSelected`.
    /// </summary>
    private void MarkSelection()
    {
        Root.IsSelected = _selection.Contains(Root);
        foreach (FolderNode node in _watched)
            node.IsSelected = _selection.Contains(node);

        HeaderTitle = BuildHeaderTitle();
    }

    /// <summary>Título de la cabecera: la carpeta, o «N carpetas · M fotos» con varias.</summary>
    private string BuildHeaderTitle()
    {
        IReadOnlyList<FolderNode> folders = TopSelectedNodes();
        if (folders.Count <= 1)
            return Selected?.DisplayName ?? Root.DisplayName;

        int photos = 0;
        foreach (FolderNode folder in folders)
            photos += folder.PhotoCount;
        return $"{folders.Count} carpetas · {photos.ToString("N0", Spanish)} fotos";
    }

    /// <summary>Avisa de la selección solo si su conjunto de rutas cambió.</summary>
    private void AnnounceSelectionChanged()
    {
        string key = SelectionKey();
        if (string.Equals(key, _announcedKey, StringComparison.Ordinal))
            return;

        _announcedKey = key;
        SelectedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clave estable de la selección (rutas ordenadas), para no reavisar por lo mismo.</summary>
    private string SelectionKey() =>
        string.Join('\n', _selection.Select(node => node.RelPath).OrderBy(path => path, StringComparer.Ordinal));

    /// <summary>Clic en el nombre: solo esa carpeta; pasa a ser el ancla.</summary>
    public void SelectSingle(FolderNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ApplySelection(new[] { node }, node, node);
    }

    /// <summary>Ctrl+clic: añade o quita esa carpeta; el ancla pasa a ella.</summary>
    public void ToggleSelection(FolderNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        // «Toda la colección» es exclusiva: Ctrl+clic sobre ella equivale a clic.
        if (node.IsRoot)
        {
            SelectSingle(Root);
            return;
        }

        var nodes = new List<FolderNode>(_selection);
        nodes.Remove(Root);
        bool removing = nodes.Remove(node);
        if (!removing)
            nodes.Add(node);

        if (nodes.Count == 0)
        {
            SelectSingle(Root);
            return;
        }

        FolderNode primary = removing ? nodes[^1] : node;
        ApplySelection(nodes, primary, node, node);
    }

    /// <summary>Mayús+clic: intervalo visible desde el ancla (sustituye la selección).</summary>
    public void ExtendSelection(FolderNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ApplySelection(RangeWithoutRoot(_anchor ?? node, node), node, _anchor ?? node);
    }

    /// <summary>Ctrl+Mayús+clic: añade a la selección el intervalo visible desde el ancla.</summary>
    public void AddRange(FolderNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var nodes = new List<FolderNode>(_selection);
        nodes.Remove(Root);
        foreach (FolderNode row in RangeWithoutRoot(_anchor ?? node, node))
        {
            if (!nodes.Contains(row))
                nodes.Add(row);
        }

        if (nodes.Count == 0)
        {
            SelectSingle(Root);
            return;
        }

        ApplySelection(nodes, node, _anchor ?? node);
    }

    /// <summary>
    /// Intervalo visible desde el ancla, sin la raíz cuando abarca más filas: «Toda la colección» es
    /// exclusiva y no convive con carpetas.
    /// </summary>
    private IReadOnlyList<FolderNode> RangeWithoutRoot(FolderNode from, FolderNode to)
    {
        IReadOnlyList<FolderNode> range = VisibleRange(from, to);
        if (range.Count <= 1 || range.All(node => !node.IsRoot))
            return range;

        return range.Where(node => !node.IsRoot).ToArray();
    }

    /// <summary>↑↓ mueve foco y selección; Mayús+↑↓ amplía el intervalo desde el ancla.</summary>
    public void MoveFocus(int delta, bool extend)
    {
        IReadOnlyList<FolderNode> rows = VisibleRows();
        if (rows.Count == 0)
            return;

        FolderNode node = rows[MoveIndex(rows, delta)];
        if (extend)
            ExtendSelection(node);
        else
            SelectSingle(node);
    }

    /// <summary>Ctrl+↑↓ mueve solo el foco, sin cambiar la selección.</summary>
    public void MoveFocusOnly(int delta)
    {
        IReadOnlyList<FolderNode> rows = VisibleRows();
        if (rows.Count == 0)
            return;

        Focused = rows[MoveIndex(rows, delta)];
    }

    /// <summary>Ctrl+Espacio: añade o quita la fila con el foco.</summary>
    public void ToggleFocused() => ToggleSelection(Focused ?? Selected ?? Root);

    /// <summary>
    /// Carpetas seleccionadas sin repetir: si una contiene a otra, solo cuenta la de arriba. La lista
    /// vacía significa toda la colección (raíz seleccionada o nada).
    /// </summary>
    public IReadOnlyList<string> SelectedFolderPaths() =>
        TopSelectedNodes().Select(node => node.RelPath).ToArray();

    /// <summary>Filas seleccionadas de más arriba: las que contienen a otra seleccionada se descartan.</summary>
    private IReadOnlyList<FolderNode> TopSelectedNodes()
    {
        if (_selection.Contains(Root))
            return Array.Empty<FolderNode>();

        var all = new List<FolderNode>();
        Collect(Root, all);

        var top = new List<FolderNode>();
        foreach (FolderNode node in all)
        {
            if (node.IsRoot || !_selection.Contains(node))
                continue;
            if (top.Any(parent => node.RelPath.StartsWith(parent.RelPath + "/", StringComparison.OrdinalIgnoreCase)))
                continue;
            top.Add(node);
        }

        return top;
    }

    private int MoveIndex(IReadOnlyList<FolderNode> rows, int delta)
    {
        FolderNode? current = Focused ?? Selected;
        int index = current is null ? -1 : IndexOf(rows, current);
        if (index < 0)
            index = 0;
        return Math.Clamp(index + delta, 0, rows.Count - 1);
    }

    /// <summary>
    /// Instala una selección de varias filas y avisa a la rejilla. <paramref name="primary"/> es la
    /// fila que sale en la cabecera y <paramref name="focus"/> la que queda con el anillo de teclado
    /// (la pulsada, aunque se haya quitado de la selección).
    /// </summary>
    private void ApplySelection(IReadOnlyList<FolderNode> nodes, FolderNode primary, FolderNode anchor,
        FolderNode? focus = null)
    {
        _selection.Clear();
        foreach (FolderNode node in nodes)
        {
            if (!_selection.Contains(node))
                _selection.Add(node);
        }

        if (_selection.Count == 0)
            _selection.Add(Root);

        FolderNode chosen = _selection.Contains(primary) ? primary : _selection[^1];
        _anchor = anchor;
        _selectedPath = chosen.RelPath;
        Focused = focus ?? chosen;

        _syncingSelection = true;
        try
        {
            if (!ReferenceEquals(Selected, chosen))
            {
#pragma warning disable MVVMTK0034
                selected = chosen;
#pragma warning restore MVVMTK0034
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        // El campo va directo (para no reinterpretar la selección): hay que avisar a mano a la cabecera.
        OnPropertyChanged(nameof(Selected));
        MarkSelection();
        AnnounceSelectionChanged();
    }

    /// <summary>Filas del árbol que se ven ahora: la raíz y las carpetas desplegadas.</summary>
    private IReadOnlyList<FolderNode> VisibleRows()
    {
        var rows = new List<FolderNode>();
        CollectVisible(Root, rows);
        return rows;
    }

    private static void CollectVisible(FolderNode node, List<FolderNode> rows)
    {
        rows.Add(node);
        if (!node.IsExpanded)
            return;
        foreach (FolderNode child in node.Children)
            CollectVisible(child, rows);
    }

    /// <summary>Intervalo de filas visibles entre dos nodos, sin exigir que ambos estén desplegados.</summary>
    private IReadOnlyList<FolderNode> VisibleRange(FolderNode from, FolderNode to)
    {
        IReadOnlyList<FolderNode> rows = VisibleRows();
        int start = IndexOf(rows, from);
        int end = IndexOf(rows, to);
        if (start < 0 || end < 0)
            return new[] { to };

        if (start > end)
            (start, end) = (end, start);
        var range = new List<FolderNode>(end - start + 1);
        for (int index = start; index <= end; index++)
            range.Add(rows[index]);
        return range;
    }

    private static int IndexOf(IReadOnlyList<FolderNode> rows, FolderNode node)
    {
        for (int index = 0; index < rows.Count; index++)
        {
            if (ReferenceEquals(rows[index], node))
                return index;
        }

        return -1;
    }

    private static void Collect(FolderNode node, List<FolderNode> all)
    {
        all.Add(node);
        foreach (FolderNode child in node.Children)
            Collect(child, all);
    }

    /// <summary>
    /// La raíz «Toda la colección» no se pliega: al no llevar chevron, si se cerrara con ← o doble
    /// clic no habría forma de reabrirla y desaparecerían todas las carpetas.
    /// </summary>
    private void OnRootPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FolderNode.IsExpanded) && !Root.IsExpanded)
            Root.IsExpanded = true;
    }

    /// <summary>Reconstruye el árbol desde la base; conserva expansión y selección por ruta.</summary>
    public void Reload() => ApplySnapshot(BuildSnapshot());

    /// <summary>
    /// Selecciona la fila de la ruta indicada (o la raíz «Toda la colección» si es null o vacía)
    /// sin recargar el árbol. Lo usa el historial para dejar resaltada la carpeta restaurada.
    /// </summary>
    public void SelectPath(string? relPath)
    {
        FolderNode target = string.IsNullOrEmpty(relPath) ? Root : Find(Root, relPath) ?? Root;
        if (!ReferenceEquals(Selected, target) || _selection.Count != 1)
            Selected = target;
    }

    /// <summary>
    /// Selecciona varias carpetas de una vez por sus rutas (la raíz si la lista está vacía). Lo usa
    /// el historial para restaurar la selección múltiple sin recargar el árbol.
    /// </summary>
    public void SelectPaths(IReadOnlyList<string> relPaths)
    {
        if (relPaths is null || relPaths.Count == 0)
        {
            SelectPath(null);
            return;
        }

        var nodes = new List<FolderNode>(relPaths.Count);
        foreach (string path in relPaths)
        {
            if (string.IsNullOrEmpty(path))
                continue;
            FolderNode? found = Find(Root, path);
            if (found is not null && !nodes.Contains(found))
                nodes.Add(found);
        }

        // Las rutas que ya no están en el árbol se ignoran; «Toda la colección» solo si no queda
        // ninguna carpeta (es exclusiva).
        if (nodes.Count == 0)
        {
            SelectPath(null);
            return;
        }

        if (nodes.Count == 1)
        {
            SelectPath(nodes[0].RelPath);
            return;
        }

        ApplySelection(nodes, nodes[0], nodes[0]);
    }

    /// <summary>
    /// Reconstruye el árbol leyendo la base fuera del hilo de interfaz y aplicándolo en él.
    /// La usa la vista; las pruebas usan <see cref="Reload"/> (síncrono).
    /// </summary>
    public async Task ReloadAsync()
    {
        if (Dispatcher is null)
        {
            Reload();
            return;
        }

        TreeSnapshot snapshot = await BackgroundTask.OffUiAsync(Dispatcher, BuildSnapshot).ConfigureAwait(true);
        ApplySnapshot(snapshot);
    }

    /// <summary>Menú contextual: abre el panel de análisis con esta carpeta como ámbito.</summary>
    [RelayCommand]
    private void Analyze(FolderNode node)
    {
        if (node is null)
            return;
        AnalyzeRequested?.Invoke(this, node);
    }

    /// <summary>Menú contextual: añade o edita la nota de la carpeta.</summary>
    [RelayCommand]
    private void EditNote(FolderNode node)
    {
        if (node is null || _services.Session is null)
            return;

        Folder? folder = _services.TryWithDatabase(session => session.Db.Catalog.GetFolder(node.RelPath));
        if (folder is null)
            return;

        string? note = _services.Dialogs.Prompt("Nota de la carpeta", "Escribe lo que sepas de esta carpeta", folder.Note);
        if (note is null)
            return;

        try
        {
            if (!_services.TryWithDatabase(session =>
                    session.Db.Catalog.SetFolderNote(folder.Id, string.IsNullOrWhiteSpace(note) ? null : note.Trim())))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Menú contextual: fija el lugar de la carpeta.</summary>
    [RelayCommand]
    private void SetPlace(FolderNode node)
    {
        if (node is null || _services.Session is null)
            return;

        Folder? folder = _services.TryWithDatabase(session => session.Db.Catalog.GetFolder(node.RelPath));
        if (folder is null)
            return;

        string? text = _services.Dialogs.Prompt("Lugar de la carpeta", "España › Madrid › Casa", null);
        if (text is null)
            return;

        long? placeId = null;
        string[] parts = text.Split(new[] { '›', '>' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim()).Where(part => part.Length > 0).ToArray();
        if (parts.Length > 0)
        {
            placeId = _services.TryWithDatabase<long?>(session => session.Db.Catalog.EnsurePlace(parts));
        }

        try
        {
            if (!_services.TryWithDatabase(session => session.Db.Catalog.SetFolderPlace(folder.Id, placeId)))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Menú contextual: abre la carpeta en el Explorador de Windows.</summary>
    [RelayCommand]
    private void ShowInExplorer(FolderNode node)
    {
        if (node is null || _services.Session is null)
            return;

        try
        {
            string path = RelPath.ToAbsolute(_services.Session.RootPath, node.RelPath);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se pudo abrir la carpeta", ex.Message);
        }
    }

    /// <summary>Cabecera del árbol: pliega todas las carpetas.</summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (FolderNode node in _watched)
            node.IsExpanded = false;
    }

    private TreeSnapshot BuildSnapshot() =>
        _services.TryWithDatabase(BuildSnapshotCore)
            ?? new TreeSnapshot(new List<FolderNode>(), 0);

    private TreeSnapshot BuildSnapshotCore(CollectionSession session)
    {
        Catalog catalog = session.Db.Catalog;
        IReadOnlyList<Folder> folders = catalog.GetFolders();
        IReadOnlyDictionary<long, int> directCounts = catalog.CountPhotosPerFolder();
        // Una carpeta ignorada sigue en la base (sus fotos quedan ausentes, por si se deja de
        // ignorar), pero no se muestra, ni ella ni lo que cuelga de ella.
        ScanRules rules = ScanRules.FromCatalog(catalog);

        var nodes = new Dictionary<long, FolderNode>();
        var parents = new Dictionary<long, long?>();
        foreach (Folder folder in folders)
        {
            if (_services.IsClosing)
                return new TreeSnapshot(new List<FolderNode>(), 0);
            if (folder.RelPath.Length == 0 || IsUnderIgnoredFolder(folder.RelPath, rules))
                continue;

            nodes[folder.Id] = new FolderNode(folder.Id, folder.RelPath, folder.Name,
                directCounts.TryGetValue(folder.Id, out int direct) ? direct : 0,
                folder.Note is not null);
            parents[folder.Id] = folder.ParentId;
        }

        var roots = new List<FolderNode>();
        foreach (Folder folder in folders)
        {
            if (_services.IsClosing)
                return new TreeSnapshot(new List<FolderNode>(), 0);
            if (folder.RelPath.Length == 0 || !nodes.TryGetValue(folder.Id, out FolderNode? node))
                continue;

            long? parentId = parents[folder.Id];
            if (parentId is long id && nodes.TryGetValue(id, out FolderNode? parent))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }

        foreach (FolderNode node in nodes.Values)
            node.PhotoCount = Total(node);
        foreach (FolderNode root in roots)
            SetLevel(root, 1);

        if (_services.Negatives is { } negatives)
        {
            foreach (FolderNode root in roots)
                FillRoll(root, negatives);
        }

        // Una carpeta cuyas fotos están todas ausentes (la carpeta se borró del disco) deja de
        // verse, pero no se oculta una carpeta vacía que nunca tuvo fotos: esa sigue a la vista.
        IReadOnlyDictionary<long, int> allCounts = catalog.CountAllPhotosPerFolder();
        var hidden = new HashSet<FolderNode>(nodes.Values.Where(node =>
            allCounts.TryGetValue(node.FolderId, out int all) && all > 0 && node.PhotoCount == 0));
        if (hidden.Count > 0)
        {
            foreach (FolderNode node in hidden)
            {
                long? parentId = parents[node.FolderId];
                if (parentId is long id && nodes.TryGetValue(id, out FolderNode? parent))
                    parent.Children.Remove(node);
                else
                    roots.Remove(node);
            }
        }

        foreach (FolderNode root in roots)
            OrderChildren(root);

        int rootCount = 0;
        foreach (FolderNode root in roots)
            rootCount += root.PhotoCount;

        return new TreeSnapshot(roots, rootCount);
    }

    /// <summary>Pone el punto de estado del carrete en el nodo de primer nivel de su carpeta.</summary>
    private static void FillRoll(FolderNode node, NegativesService negatives)
    {
        RollLink? roll = negatives.RollForFolder(node.RelPath);
        if (roll is null)
            return;

        node.RollStatusColor = RollStatusColors.For(roll.Status);
        node.RollTooltip = string.IsNullOrWhiteSpace(roll.Film)
            ? roll.Status
            : $"{roll.Status} · {roll.Film}";
    }

    private static bool IsUnderIgnoredFolder(string relPath, ScanRules rules) =>
        relPath.Split('/').Any(rules.IsIgnoredFolder);

    private static void SetLevel(FolderNode node, int level)
    {
        node.Level = level;
        foreach (FolderNode child in node.Children)
            SetLevel(child, level + 1);
    }

    private void ApplySnapshot(TreeSnapshot snapshot)
    {
        // La selección y el ancla se conservan por ruta: los nodos se rehacen al recargar.
        string[] selectedPaths = _selection.Select(node => node.RelPath).ToArray();
        string primaryPath = _selectedPath ?? Selected?.RelPath ?? string.Empty;
        string? anchorPath = _anchor?.RelPath;

        foreach (FolderNode node in _watched)
            node.PropertyChanged -= OnNodePropertyChanged;
        _watched.Clear();

        Root.Children.Clear();
        foreach (FolderNode node in snapshot.Roots)
            Root.Children.Add(node);

        Root.PhotoCount = snapshot.RootCount;

        foreach (FolderNode node in snapshot.Roots)
            Watch(node);

        RestoreSelection(selectedPaths, primaryPath, anchorPath);

        // Recién abierta (o si la selección desapareció) la fila seleccionada es la raíz.
        if (_selection.Count == 0)
            Selected = Root;
    }

    /// <summary>Rehace la selección sobre las instancias nuevas conservando rutas, sin volver a avisar.</summary>
    private void RestoreSelection(IReadOnlyList<string> selectedPaths, string primaryPath, string? anchorPath)
    {
        var nodes = new List<FolderNode>(selectedPaths.Count);
        foreach (string path in selectedPaths)
        {
            FolderNode? found = string.IsNullOrEmpty(path) ? Root : Find(Root, path);
            if (found is not null && !nodes.Contains(found))
                nodes.Add(found);
        }

        _selection.Clear();
        if (nodes.Count == 0)
            return;

        FolderNode primary = nodes.FirstOrDefault(node =>
            string.Equals(node.RelPath, primaryPath, StringComparison.OrdinalIgnoreCase)) ?? nodes[0];
        FolderNode anchor = anchorPath is null
            ? primary
            : (string.IsNullOrEmpty(anchorPath) ? Root : Find(Root, anchorPath) ?? primary);

        _selection.Clear();
        _selection.AddRange(nodes);
        _anchor = _selection.Contains(anchor) ? anchor : primary;
        _selectedPath = primary.RelPath;
        Focused = primary;

        _syncingSelection = true;
        try
        {
            if (!ReferenceEquals(Selected, primary))
            {
#pragma warning disable MVVMTK0034
                selected = primary;
#pragma warning restore MVVMTK0034
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        OnPropertyChanged(nameof(Selected));
        _announcedKey = SelectionKey();
        MarkSelection();
    }

    private void Watch(FolderNode node)
    {
        node.IsExpanded = _expanded.Contains(node.RelPath);
        node.PropertyChanged += OnNodePropertyChanged;
        _watched.Add(node);
        foreach (FolderNode child in node.Children)
            Watch(child);
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FolderNode.IsExpanded) || sender is not FolderNode node)
            return;

        if (node.IsExpanded)
            _expanded.Add(node.RelPath);
        else
            _expanded.Remove(node.RelPath);
    }

    private static int Total(FolderNode node)
    {
        int total = node.PhotoCount;
        foreach (FolderNode child in node.Children)
            total += Total(child);
        return total;
    }

    private static void OrderChildren(FolderNode node)
    {
        bool allDated = node.Children.Count > 0 && node.Children.All(child => child.Date is not null);
        List<FolderNode> ordered = allDated
            ? node.Children.OrderBy(child => child.Date!.Value.SortKey, StringComparer.Ordinal).ToList()
            : node.Children.OrderBy(child => child.Name, NaturalComparer.Instance).ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            int current = node.Children.IndexOf(ordered[i]);
            if (current != i)
                node.Children.Move(current, i);
        }

        foreach (FolderNode child in node.Children)
            OrderChildren(child);
    }

    /// <summary>Despliega las carpetas que contienen la seleccionada, para que su fila exista.</summary>
    public void ExpandToSelected()
    {
        foreach (FolderNode ancestor in AncestorsOfSelected())
            ancestor.IsExpanded = true;
    }

    /// <summary>Carpetas que contienen la seleccionada, de la raíz hacia dentro; vacía si es la raíz.</summary>
    internal IReadOnlyList<FolderNode> AncestorsOfSelected()
    {
        var path = new List<FolderNode>();
        if (Selected is { } selected)
            CollectAncestors(Root, selected, path);
        return path;
    }

    private static bool CollectAncestors(FolderNode node, FolderNode target, List<FolderNode> path)
    {
        if (ReferenceEquals(node, target))
            return true;

        path.Add(node);
        foreach (FolderNode child in node.Children)
        {
            if (CollectAncestors(child, target, path))
                return true;
        }

        path.RemoveAt(path.Count - 1);
        return false;
    }

    private static FolderNode? Find(FolderNode node, string relPath)
    {
        if (string.Equals(node.RelPath, relPath, StringComparison.OrdinalIgnoreCase))
            return node;

        foreach (FolderNode child in node.Children)
        {
            FolderNode? found = Find(child, relPath);
            if (found is not null)
                return found;
        }

        return null;
    }

    /// <summary>Árbol recién leído, listo para colgar de la raíz en el hilo de interfaz.</summary>
    private sealed record TreeSnapshot(List<FolderNode> Roots, int RootCount);
}
