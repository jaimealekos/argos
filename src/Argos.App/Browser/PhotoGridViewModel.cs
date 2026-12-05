using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Dates;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Search;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// Rejilla de miniaturas: mantiene las celdas del resultado actual, la selección y el foco, y
/// aplica los filtros en segundo plano descartando resultados obsoletos. Las celdas se crean solo
/// con identificador y nombre; los atributos de las insignias se cargan por lotes bajo demanda.
/// </summary>
public partial class PhotoGridViewModel : ObservableObject, IDisposable
{
    internal const double MinCellSize = 96;
    internal const double MaxCellSize = 400;

    /// <summary>Celdas cuyos atributos se piden en cuanto se aplica un filtro (la primera pantalla).</summary>
    private const int InitialAttributeBatch = 240;

    /// <summary>Espera sin cambios del deslizador antes de guardar el tamaño de celda.</summary>
    private const int CellSizeDebounceMilliseconds = 400;

    /// <summary>
    /// Espera sin avisos nuevos antes de reordenar y refiltrar la rejilla. Agrupa las escrituras de
    /// una edición en lote (varias fotos guardadas seguidas) en una sola consulta.
    /// </summary>
    internal static readonly TimeSpan PhotosChangedReorderDelay = TimeSpan.FromMilliseconds(150);

    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private readonly PhotoQuery _query;
    private readonly CollectionSession _session;

    private List<PhotoCell> _cells = new();
    private Dictionary<long, PhotoCell> _cellsById = new();
    private List<GridItem> _items = new();
    private readonly HashSet<long> _loadedAttributes = new();
    private PhotoFilter _lastFilter = new();
    private PhotoSort _lastSort = PhotoSort.FolderThenName;
    private long? _scopeFolderId;
    private int _totalPhotos;
    private int _applyToken;
    private int _summaryVersion;
    private long? _pendingCurrent;
    private Task _pendingRefresh = Task.CompletedTask;
    private Task _pendingSortRefresh = Task.CompletedTask;
    private Task _pendingPhotosReorder = Task.CompletedTask;
    private readonly HashSet<long> _pendingReorderIds = new();
    private CancellationTokenSource? _reorderDebounce;
    private int _reorderVersion;
    private System.Windows.Threading.DispatcherTimer? _cellSizeDebounce;
    private bool _disposed;
    private readonly Argos.Core.Audio.AudioNotes? _audioNotes;

    /// <summary>Crea la rejilla sobre una colección abierta.</summary>
    /// <exception cref="InvalidOperationException">Si no hay colección abierta.</exception>
    public PhotoGridViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        if (services.Session is null)
            throw new InvalidOperationException("La rejilla de miniaturas necesita una colección abierta.");

        _session = services.Session;
        _query = new PhotoQuery(services.Session.Db);
        cellSize = Math.Clamp(services.Settings.ThumbnailSize, MinCellSize, MaxCellSize);
        showMonthSpines = LoadMonthSpines(services);
        RefreshLabelMetrics();
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
        _services.PhotosChanged += OnPhotosChanged;
        // Crear o borrar notas cambia el micrófono de la miniatura: se refresca al momento, sin
        // esperar a recargar la carpeta (tarea 165). Es la instancia de la colección de esta rejilla.
        _audioNotes = services.AudioNotes;
        if (_audioNotes is not null)
            _audioNotes.Changed += OnAudioNotesChanged;
    }

    /// <summary>Celdas del resultado actual; se reemplazan enteras al cambiar el filtro.</summary>
    public IReadOnlyList<PhotoCell> Cells => _cells;

    /// <summary>
    /// Secuencia que pinta la rejilla: las celdas con un lomo de año antes de la primera foto de
    /// cada año y, con la casilla «Meses», un lomo de mes en cada cambio de mes (docs/DISENO.md
    /// §14.3.2 y §15.7). La selección, el teclado y el contador usan solo <see cref="Cells"/>.
    /// </summary>
    public IReadOnlyList<GridItem> Items => _items;

    /// <summary>Fotos seleccionadas, en orden de selección.</summary>
    public ObservableCollection<PhotoCell> Selection { get; } = new();

    /// <summary>Celda con el foco del teclado.</summary>
    [ObservableProperty]
    private PhotoCell? current;

    /// <summary>Lado de la celda en píxeles (96..400); persiste en los ajustes.</summary>
    [ObservableProperty]
    private double cellSize;

    /// <summary>Orden del resultado.</summary>
    [ObservableProperty]
    private PhotoSort sort = PhotoSort.FolderThenName;

    /// <summary>Texto del contador de resultados («36 fotos», «12 de 14.210 fotos»).</summary>
    public string ResultText
    {
        get
        {
            int count = _cells.Count;
            if (_lastFilter.IsEmpty && count == _totalPhotos)
                return count == 1 ? "1 foto" : $"{Number(count)} fotos";
            return $"{Number(count)} de {Number(_totalPhotos)} fotos";
        }
    }

    /// <summary>No hay celdas que mostrar con el filtro actual.</summary>
    public bool IsEmpty => _cells.Count == 0;

    /// <summary>Título del estado vacío (docs/DISENO.md §8.2.3).</summary>
    [ObservableProperty]
    private string emptyTitle = string.Empty;

    /// <summary>Texto explicativo del estado vacío.</summary>
    [ObservableProperty]
    private string emptyMessage = string.Empty;

    /// <summary>El estado vacío ofrece el botón «Quitar filtros».</summary>
    [ObservableProperty]
    private bool emptyHasFilters;

    /// <summary>Nombre visible del orden actual, con su sentido.</summary>
    public string SortText => Sort switch
    {
        PhotoSort.FolderThenName => "Nombre (A-Z)",
        PhotoSort.FolderThenNameDesc => "Nombre (Z-A)",
        PhotoSort.DateAsc => "Fecha (antiguas primero)",
        PhotoSort.DateDesc => "Fecha (recientes primero)",
        PhotoSort.RatingAsc => "Valoración (menos primero)",
        PhotoSort.RatingDesc => "Valoración (más primero)",
        PhotoSort.Relevance => "Parecido",
        _ => "Nombre (A-Z)",
    };

    /// <summary>La vista abre el visor con las celdas actuales y la actual.</summary>
    public event EventHandler? OpenViewerRequested;

    /// <summary>Cambió la portada de una carpeta; el árbol debe refrescarse.</summary>
    public event EventHandler? FolderCoverChanged;

    /// <summary>Cambió la selección (una sola vez por operación, sin O(n²)).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>«Más como esta»: la pantalla Principal resuelve la búsqueda por contenido.</summary>
    public event EventHandler<long>? MoreLikeThisRequested;

    /// <summary>
    /// Retardo inyectable antes de cada consulta, para poder probar la carrera entre dos
    /// <see cref="ApplyAsync"/> seguidos de forma determinista.
    /// </summary>
    internal Func<PhotoFilter, Task>? DelayHook { get; set; }

    /// <summary>
    /// Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas), en cuyo caso el
    /// refresco de atributos y las escrituras se hacen en el hilo que llama. Inyectable en pruebas.
    /// </summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>Espera a que termine el refresco de atributos en curso; lo usan las pruebas.</summary>
    internal Task WaitForRefreshAsync() => _pendingRefresh;

    /// <summary>Espera a que termine el reordenado en curso; lo usan las pruebas.</summary>
    internal Task WaitForSortRefreshAsync() => _pendingSortRefresh;

    /// <summary>Espera a que termine el reordenado por <see cref="AppServices.PhotosChanged"/>.</summary>
    internal Task WaitForPhotosReorderAsync() => _pendingPhotosReorder;

    /// <summary>Espera configurable antes de reordenar por <see cref="AppServices.PhotosChanged"/>.</summary>
    internal TimeSpan ReorderDelay { get; set; } = PhotosChangedReorderDelay;

    /// <summary>Espera inyectable en pruebas para controlar el agrupado de avisos.</summary>
    internal Func<TimeSpan, CancellationToken, Task> ReorderDelayHook { get; set; } = Task.Delay;

    /// <summary>
    /// Foto que debe quedar a la vista tras un reordenado (la actual). La vista la consume con
    /// <see cref="TakeScrollAnchor"/> después de recibir la lista nueva.
    /// </summary>
    internal long? ScrollAnchorId { get; private set; }

    /// <summary>Toma y limpia el ancla de desplazamiento del próximo reordenado.</summary>
    internal long? TakeScrollAnchor()
    {
        long? anchor = ScrollAnchorId;
        ScrollAnchorId = null;
        return anchor;
    }

    /// <summary>
    /// Suelta el aviso compartido de fotos cambiadas y el temporizador del tamaño. La llama la
    /// vista al descargarse para que una rejilla antigua no siga escuchando ni quede viva.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.PhotosChanged -= OnPhotosChanged;
        if (_audioNotes is not null)
            _audioNotes.Changed -= OnAudioNotesChanged;
        _reorderDebounce?.Cancel();
        _reorderDebounce?.Dispose();
        _reorderDebounce = null;
        _cellSizeDebounce?.Stop();
        _cellSizeDebounce = null;
    }

    /// <summary>Consulta en segundo plano y reemplaza las celdas; descarta resultados obsoletos.</summary>
    public async Task ApplyAsync(PhotoFilter filter, IReadOnlyList<ContentHit>? contentHits = null)
    {
        if (filter is null)
            throw new ArgumentNullException(nameof(filter));

        int token = Interlocked.Increment(ref _applyToken);
        PhotoFilter effective = filter;
        PhotoSort order = Sort;
        if (contentHits is not null)
        {
            effective = filter with { RestrictToPhotoIds = contentHits.Select(hit => hit.PhotoId).ToArray() };
            order = PhotoSort.Relevance;
        }

        PhotoFilter captured = effective;
        PhotoSort capturedSort = order;
        (List<PhotoRef>? refs, int total, long? scope, long? cover) = await Task.Run(async () =>
        {
            if (DelayHook is { } hook)
                await hook(captured).ConfigureAwait(false);

            return _services.TryWithDatabase(session =>
            {
                if (!ReferenceEquals(session, _session))
                    return default;
                Catalog catalog = session.Db.Catalog;
                IReadOnlyList<PhotoRef> found = _query.RunRefs(captured, capturedSort);
                int all = catalog.CountPhotos();
                // Con una sola carpeta se marca su portada; con varias no hay una sola portada.
                string? scopePath = captured.FolderRelPaths.Count == 1 ? captured.FolderRelPaths[0] : captured.FolderRelPath;
                long? scopeFolder = ResolveFolderId(session, scopePath);
                long? coverPhoto = scopeFolder is long folderId ? catalog.GetEffectiveCover(folderId) : null;
                return (found.ToList(), all, scopeFolder, coverPhoto);
            });
        }).ConfigureAwait(true);

        if (refs is null || token != Volatile.Read(ref _applyToken))
            return;

        _lastFilter = effective;
        _lastSort = order;
        _scopeFolderId = scope;
        _totalPhotos = total;
        _loadedAttributes.Clear();
        long? previousCurrent = Current?.PhotoId;
        long[] previousSelection = Selection.Select(cell => cell.PhotoId).ToArray();
        bool hadPendingCurrent = _pendingCurrent is not null;
        _cells = refs.Select(reference => new PhotoCell(reference.Id, reference.FileName, reference.FolderRelPath)).ToList();
        _cellsById = _cells.ToDictionary(cell => cell.PhotoId);
        foreach (PhotoCell cell in _cells)
        {
            if (cover is long coverId && cell.PhotoId == coverId)
                cell.IsCover = true;
        }

        // Una recarga (escaneo, cambio de orden) no debe perder el foco: se conserva la foto actual
        // si sigue en el resultado; si no, se cae a la primera. Un id pendiente (restaurar historial)
        // manda sobre la foto actual: es la que el usuario había seleccionado.
        long? wanted = _pendingCurrent ?? previousCurrent;
        _pendingCurrent = null;
        PhotoCell? preserved = wanted is long wantedId
            ? _cellsById.GetValueOrDefault(wantedId)
            : null;
        ClearSelectionCore();
        Current = preserved ?? (_cells.Count > 0 ? _cells[0] : null);

        // Un reordenado no debe perder la selección múltiple: se recuperan las mismas fotos por id.
        // Si el foco venía pedido (historial), manda esa foto y la selección se reduce a ella.
        List<PhotoCell> preservedSelection = hadPendingCurrent
            ? new List<PhotoCell>()
            : previousSelection
                .Select(id => _cellsById.GetValueOrDefault(id))
                .Where(cell => cell is not null)
                .Select(cell => cell!)
                .ToList();
        if (preservedSelection.Count > 0)
        {
            foreach (PhotoCell cell in preservedSelection)
            {
                cell.IsSelected = true;
                Selection.Add(cell);
            }
        }
        else if (preserved is not null)
        {
            preserved.IsSelected = true;
            Selection.Add(preserved);
        }
        UpdateEmptyState(filter);

        // Marbetes (primera foto de cada carpeta) y lomos de año y mes, antes de notificar para no
        // pintar la secuencia vieja con la selección nueva (docs/DISENO.md §14.3.2 y §15.7). El
        // marbete sale en todos los órdenes menos «Parecido»; los lomos, solo con orden por fecha.
        if (_cells.Count > 0 && ShowsFolderLabels(order))
            await BuildGroupsAsync(token).ConfigureAwait(true);

        if (_cells.Count > 0 && ShowsSpines(order))
            await BuildSequenceAsync(token).ConfigureAwait(true);
        else
            _items = _cells.Cast<GridItem>().ToList();

        OnPropertyChanged(nameof(Cells));
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(IsEmpty));
        NotifyCommandsChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);

        if (_cells.Count > 0)
        {
            long[] firstScreen = _cells.Take(InitialAttributeBatch).Select(cell => cell.PhotoId).ToArray();
            await LoadAttributesAsync(firstScreen).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Estado vacío específico de la búsqueda por contenido cuando todavía no hay vectores
    /// analizados: la rejilla se queda sin celdas y muestra el aviso con el botón de analizar.
    /// </summary>
    public void ShowContentIndexEmpty()
    {
        _lastFilter = new PhotoFilter();
        _scopeFolderId = null;
        _loadedAttributes.Clear();
        _cells = new List<PhotoCell>();
        _cellsById = new Dictionary<long, PhotoCell>();
        _items = new List<GridItem>();
        Current = null;
        ClearSelectionCore();
        EmptyHasFilters = false;
        EmptyTitle = "Todavía no he analizado el contenido de las fotos";
        EmptyMessage = "Argos todavía no ha mirado lo que sale en las fotos. " +
            "Analízalas para poder buscar por lo que aparece en ellas.";
        OnPropertyChanged(nameof(Cells));
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(IsEmpty));
        NotifyCommandsChanged();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Carga en una sola tanda los atributos de las celdas indicadas (las visibles). La llama la
    /// vista al materializar filas; no hace nada si las fotos ya no están en el resultado.
    /// </summary>
    public async Task LoadAttributesAsync(IReadOnlyList<long> photoIds)
    {
        if (photoIds is null || photoIds.Count == 0 || _services.Session is null)
            return;

        long[] ids = photoIds.Where(id => id > 0 && !_loadedAttributes.Contains(id)).Distinct().ToArray();
        if (ids.Length == 0)
            return;

        // En la misma tanda: los atributos de las insignias y la fecha de toma de la que sale la
        // fecha efectiva del globo (tarea 29). Nada de esto toca el catálogo en el hilo de interfaz.
        (IReadOnlyDictionary<long, PhotoSummary> Summaries, IReadOnlyDictionary<long, string?> Taken)? data =
            await BackgroundTask.OffUiAsync(Dispatcher, () => _services.TryWithDatabase(session => (
                Summaries: session.Db.Catalog.GetPhotoSummaries(ids),
                Taken: session.Db.Catalog.GetTakenByIds(ids)))).ConfigureAwait(true);
        if (data is null)
            return;

        foreach (long id in ids)
            _loadedAttributes.Add(id);
        ApplySummaries(data.Value.Summaries);
        ApplyDates(data.Value.Taken);
    }

    /// <summary>Rellena la fecha efectiva del globo de cada celda con la fecha leída en la tanda.</summary>
    private void ApplyDates(IReadOnlyDictionary<long, string?> taken)
    {
        if (taken.Count == 0 || _cells.Count == 0)
            return;

        foreach (PhotoCell cell in _cells)
        {
            if (!taken.TryGetValue(cell.PhotoId, out string? takenText))
                continue;
            cell.DateText = EffectiveDate.Resolve(takenText, cell.FolderRelPath)?.ToText(Spanish);
        }
    }

    /// <summary>Aplica estrellas a la selección; false si la colección es de solo lectura.</summary>
    public bool SetRatingOnSelection(int rating)
    {
        IReadOnlyList<long> ids = EffectiveIds();
        if (ids.Count == 0 || IsReadOnly)
            return false;
        TaggingCommands.SetRating(_services, ids, rating);
        return true;
    }

    /// <summary>Aplica la decisión a la selección; false si la colección es de solo lectura.</summary>
    public bool SetPickOnSelection(Pick pick)
    {
        IReadOnlyList<long> ids = EffectiveIds();
        if (ids.Count == 0 || IsReadOnly)
            return false;
        TaggingCommands.SetPick(_services, ids, pick);
        return true;
    }

    /// <summary>Aplica el color a la selección; false si la colección es de solo lectura.</summary>
    public bool SetColorOnSelection(ColorLabel color)
    {
        IReadOnlyList<long> ids = EffectiveIds();
        if (ids.Count == 0 || IsReadOnly)
            return false;
        TaggingCommands.SetColor(_services, ids, color);
        return true;
    }

    /// <summary>
    /// Secuencia del visor y posición de <paramref name="photoId"/> en ella: con varias fotos
    /// seleccionadas, la selección; con una o ninguna, todas las celdas, para que las flechas
    /// pasen foto (docs/DISENO.md §8.2.5, tarea 151). Foto ausente: posición 0.
    /// </summary>
    public (IReadOnlyList<long> Ids, int Index) ViewerSequence(long photoId)
    {
        IReadOnlyList<long> selected = EffectiveIds();
        IReadOnlyList<long> ids = selected.Count > 1 ? selected : Cells.Select(cell => cell.PhotoId).ToArray();
        int index = 0;
        for (int position = 0; position < ids.Count; position++)
        {
            if (ids[position] == photoId)
            {
                index = position;
                break;
            }
        }

        return (ids, index);
    }

    /// <summary>Intro o doble clic: abre el visor.</summary>
    [RelayCommand(CanExecute = nameof(HasCurrent))]
    private void OpenViewer() => OpenViewerRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>«Usar como portada de la carpeta».</summary>
    [RelayCommand(CanExecute = nameof(CanSetCover))]
    private async Task SetAsCoverAsync()
    {
        if (Current is not { } cell || _services.Session is null)
            return;

        long photoId = cell.PhotoId;
        bool written;
        try
        {
            written = await RunDatabaseAsync(session =>
            {
                long id = _scopeFolderId
                    ?? session.Db.Catalog.GetPhoto(photoId)?.FolderId
                    ?? 0;
                session.Db.Catalog.SetFolderCover(id, photoId);
            }).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        if (!written)
            return;

        MarkCover(photoId);
        _services.RaisePhotosChanged(new[] { photoId });
        FolderCoverChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>«Portada: primera foto».</summary>
    [RelayCommand(CanExecute = nameof(CanSetCover))]
    private async Task ResetCoverAsync()
    {
        if (Current is not { } cell || _services.Session is null)
            return;

        long photoId = cell.PhotoId;
        long? effectiveCover = null;
        bool written;
        try
        {
            written = await RunDatabaseAsync(session =>
            {
                long folderId = _scopeFolderId
                    ?? session.Db.Catalog.GetPhoto(photoId)?.FolderId
                    ?? 0;
                session.Db.Catalog.SetFolderCover(folderId, null);
                effectiveCover = session.Db.Catalog.GetEffectiveCover(folderId);
            }).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        if (!written)
            return;

        MarkCover(effectiveCover);
        _services.RaisePhotosChanged(new[] { photoId });
        FolderCoverChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Abre la foto en el editor externo configurado.</summary>
    [RelayCommand(CanExecute = nameof(HasCurrent))]
    private void OpenInEditor()
    {
        if (Current is not { } cell || _services.Session is null)
            return;

        Photo? photo = _services.TryWithDatabase(session => session.Db.Catalog.GetPhoto(cell.PhotoId));
        if (photo is null)
            return;

        string path = RelPath.ToAbsolute(_services.Session.RootPath, photo.RelPath);
        try
        {
            string editor = _services.Settings.ExternalEditorPath ?? string.Empty;
            Process.Start(editor.Length > 0
                ? new ProcessStartInfo(editor, $"\"{path}\"") { UseShellExecute = true }
                : new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo abrir la foto", ex.Message);
        }
    }

    /// <summary>Muestra la foto en el Explorador de Windows.</summary>
    [RelayCommand(CanExecute = nameof(HasCurrent))]
    private void ShowInExplorer()
    {
        if (Current is not { } cell || _services.Session is null)
            return;

        Photo? photo = _services.TryWithDatabase(session => session.Db.Catalog.GetPhoto(cell.PhotoId));
        if (photo is null)
            return;

        string path = RelPath.ToAbsolute(_services.Session.RootPath, photo.RelPath);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo mostrar la foto", ex.Message);
        }
    }

    /// <summary>Gira 90° a la izquierda la selección; deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RotateLeftAsync() => await RotateAsync(-90).ConfigureAwait(true);

    /// <summary>Gira 90° a la derecha la selección; deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RotateRightAsync() => await RotateAsync(90).ConfigureAwait(true);

    /// <summary>Busca fotos parecidas a la actual por contenido (la resuelve la pantalla Principal).</summary>
    [RelayCommand(CanExecute = nameof(HasCurrent))]
    private void MoreLikeThis()
    {
        if (Current is { } cell)
            MoreLikeThisRequested?.Invoke(this, cell.PhotoId);
    }

    private async Task RotateAsync(int delta)
    {
        IReadOnlyList<long> ids = EffectiveIds();
        if (ids.Count == 0 || _services.Session is null || IsReadOnly)
            return;

        try
        {
            await RunDatabaseAsync(session =>
            {
                Catalog catalog = session.Db.Catalog;
                var targets = new Dictionary<long, int>();
                foreach (long id in ids)
                {
                    if (_services.IsClosing)
                        return;
                    int current = catalog.GetPhoto(id)?.UserRotation ?? 0;
                    targets[id] = ((current + delta) % 360 + 360) % 360;
                }

                foreach (IGrouping<int, KeyValuePair<long, int>> group in targets.GroupBy(pair => pair.Value))
                    catalog.SetUserRotation(group.Select(pair => pair.Key).ToArray(), group.Key);
            }).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        if (_services.Session is null || _services.IsClosing)
            return;

        _services.Thumbs.Invalidate(ids);
        _services.RaisePhotosChanged(ids);
    }

    private bool HasCurrent() => Current is not null;

    private bool CanSetCover() => Current is not null && !IsReadOnly;

    private bool CanEdit() => EffectiveIds().Count > 0 && !IsReadOnly;

    private bool IsReadOnly => _services.Session?.ReadOnly ?? true;

    private void UpdateEmptyState(PhotoFilter filter)
    {
        EmptyHasFilters = !filter.IsEmpty;
        if (!IsEmpty)
        {
            EmptyTitle = string.Empty;
            EmptyMessage = string.Empty;
            return;
        }

        if (!filter.IsEmpty)
        {
            EmptyTitle = "Ninguna foto cumple estos filtros";
            EmptyMessage = "Prueba a quitar alguno.";
        }
        else if (!string.IsNullOrEmpty(filter.FolderRelPath) || filter.FolderRelPaths.Count > 0)
        {
            EmptyTitle = "Esta carpeta solo tiene otras carpetas";
            EmptyMessage = "Elige una a la izquierda o mira toda la colección.";
        }
        else
        {
            EmptyTitle = "Aquí todavía no hay fotos";
            EmptyMessage = "Argos no ha encontrado imágenes en esta carpeta ni en sus subcarpetas. " +
                "Comprueba que es la carpeta correcta.";
        }
    }

    partial void OnSortChanged(PhotoSort value)
    {
        OnPropertyChanged(nameof(SortText));
        if (_services.Session is null || _cells.Count == 0 || value == _lastSort)
            return;

        // Un cambio de orden explícito sustituye a cualquier reordenado pendiente por aviso.
        _reorderDebounce?.Cancel();
        Interlocked.Increment(ref _reorderVersion);
        _pendingSortRefresh = ApplyAsync(_lastFilter, null);
        BackgroundTask.Run(_pendingSortRefresh, _services, "No puedo cambiar el orden",
            "La rejilla no se ha podido reordenar");
    }

    private void ApplySummaries(IReadOnlyDictionary<long, PhotoSummary> summaries)
    {
        if (summaries.Count == 0 || _cells.Count == 0)
            return;

        var map = new Dictionary<long, PhotoCell>(_cells.Count);
        foreach (PhotoCell cell in _cells)
            map[cell.PhotoId] = cell;

        foreach (KeyValuePair<long, PhotoSummary> entry in summaries)
        {
            if (!map.TryGetValue(entry.Key, out PhotoCell? cell))
                continue;
            ApplySummary(cell, entry.Value);
        }
    }

    private static void ApplySummary(PhotoCell cell, PhotoSummary summary)
    {
        cell.Rating = summary.Rating;
        cell.Pick = summary.Pick;
        cell.Color = summary.Color;
        cell.FaceCount = summary.FaceCount;
        cell.HasUnnamedFaces = summary.HasUnnamedFaces;
        cell.HasNote = summary.HasNote;
        cell.HasAudio = summary.HasAudio;
        cell.AudioCount = summary.AudioCount;
    }

    private static long? ResolveFolderId(CollectionSession session, string? relPath)
    {
        Catalog catalog = session.Db.Catalog;
        if (string.IsNullOrEmpty(relPath))
            return catalog.GetFolder(string.Empty)?.Id;
        return catalog.GetFolder(relPath)?.Id;
    }

    /// <summary>Deja marcada como portada solo la celda indicada (o ninguna).</summary>
    private void MarkCover(long? coverPhotoId)
    {
        foreach (PhotoCell item in _cells)
            item.IsCover = coverPhotoId is long id && item.PhotoId == id;
    }

    private void NotifyCommandsChanged()
    {
        OpenViewerCommand.NotifyCanExecuteChanged();
        SetAsCoverCommand.NotifyCanExecuteChanged();
        ResetCoverCommand.NotifyCanExecuteChanged();
        OpenInEditorCommand.NotifyCanExecuteChanged();
        ShowInExplorerCommand.NotifyCanExecuteChanged();
        RotateLeftCommand.NotifyCanExecuteChanged();
        RotateRightCommand.NotifyCanExecuteChanged();
        MoreLikeThisCommand.NotifyCanExecuteChanged();
    }

    partial void OnCellSizeChanged(double value)
    {
        double clamped = Math.Clamp(value, MinCellSize, MaxCellSize);
        if (Math.Abs(clamped - value) > 0.01)
        {
            CellSize = clamped;
            return;
        }

        // El lomo y el marbete cambian de fila de la tabla a la vez que la miniatura (§14.3.3).
        RefreshLabelMetrics();
        RefreshSpineMetrics();

        // Sin aplicación WPF (pruebas) no hay hilo de interfaz que proteger: se guarda ya.
        if (Dispatcher is null)
        {
            _services.UpdateSettings(settings => settings with { ThumbnailSize = clamped });
            return;
        }

        // El deslizador dispara muchos cambios por arrastre: se guarda solo cuando se detiene. El
        // temporizador vive en el hilo de interfaz para que la notificación no salte a otro hilo.
        _cellSizeDebounce ??= CreateCellSizeDebounce();
        _cellSizeDebounce.Stop();
        _cellSizeDebounce.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateCellSizeDebounce()
    {
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(CellSizeDebounceMilliseconds),
        };
        timer.Tick += OnCellSizeDebounceTick;
        return timer;
    }

    private void OnCellSizeDebounceTick(object? sender, EventArgs e)
    {
        _cellSizeDebounce?.Stop();
        _services.UpdateSettings(settings => settings with { ThumbnailSize = CellSize });
    }

    partial void OnCurrentChanged(PhotoCell? value) => NotifyCommandsChanged();

    /// <summary>Notas creadas, borradas o movidas: refresca las insignias de esas fotos.</summary>
    private void OnAudioNotesChanged(object? sender, Argos.Core.Audio.AudioNotesChangedEventArgs e)
    {
        if (e.PhotoIds.Count > 0)
            OnPhotosChanged(sender, e.PhotoIds);
    }

    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids)
    {
        if (_disposed || _cells.Count == 0 || !IsOwnSession())
            return;

        // El aviso puede llegar de un hilo de fondo (escaneo, nota con debounce): la rejilla solo
        // se toca en el hilo de interfaz, así que el refresco se retoma en él.
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnPhotosChanged(sender, ids));
            return;
        }

        // Primero el refresco ligero de atributos (estrellas, color, insignias), que no reordena.
        // Un contador de versión descarta las lecturas que terminan cuando ya ha llegado otra más
        // nueva: dos avisos seguidos no deben aplicar resúmenes en orden inverso.
        int version = Interlocked.Increment(ref _summaryVersion);
        if (Dispatcher is null)
        {
            _pendingRefresh = Task.CompletedTask;
            ApplyRefreshSummaries(ReadSummaries(ids), version);
        }
        else
        {
            _pendingRefresh = RefreshAttributesAsync(ids, version);
            BackgroundTask.Run(_pendingRefresh, _services, "No puedo actualizar las celdas",
                "Los cambios de las fotos no se han podido mostrar");
        }

        // Después, y solo si el cambio puede afectar al orden, al filtro o a los lomos, se programa
        // una sola consulta agrupada: una edición en lote avisa una vez por foto.
        if (MayAffectResult(ids))
            SchedulePhotosReorder(ids);
    }

    /// <summary>
    /// Indica si el cambio de estas fotos puede alterar el resultado actual: el orden (fecha o
    /// valoración), los filtros activos o los lomos/marbetes. Con orden por nombre y sin filtros,
    /// los metadatos editables no cambian nada y basta el refresco ligero.
    /// </summary>
    private bool MayAffectResult(IReadOnlyCollection<long> ids)
    {
        if (_cells.Count == 0)
            return false;

        bool inGrid = ids.Any(_cellsById.ContainsKey);
        if (inGrid)
            return SortDependsOnMutableData() || HasMutableDataFilter();

        // Una foto que aún no está en la rejilla solo puede entrar si algún filtro de datos la
        // selecciona; la carpeta no cambia al editar metadatos.
        return HasMutableDataFilter();
    }

    /// <summary>El orden actual depende de datos que se editan (fecha o estrellas).</summary>
    private bool SortDependsOnMutableData() =>
        Sort is PhotoSort.DateAsc or PhotoSort.DateDesc or PhotoSort.RatingAsc or PhotoSort.RatingDesc;

    /// <summary>
    /// Filtros que dependen de datos editables de la foto (fecha, estrellas, color, escoger,
    /// personas, lugar, nota, caras). La carpeta y las restricciones de otras vistas no cuentan:
    /// editar metadatos no las altera.
    /// </summary>
    private bool HasMutableDataFilter()
    {
        PhotoFilter filter = _lastFilter;
        return filter.PersonIds.Count > 0
            || filter.MinRating is not null
            || filter.Picks.Count > 0
            || filter.Colors.Count > 0
            || filter.YearFrom is not null
            || filter.YearTo is not null
            || filter.PlaceId is not null
            || filter.Undated
            || filter.HasUnnamedFaces is not null
            || filter.HasNote is not null
            || !string.IsNullOrWhiteSpace(filter.Text);
    }

    /// <summary>
    /// Agrupa los avisos seguidos: cada uno reinicia la espera y acumula sus ids, de modo que una
    /// edición en lote produce un único <see cref="ApplyAsync"/>.
    /// </summary>
    private void SchedulePhotosReorder(IReadOnlyCollection<long> ids)
    {
        lock (_pendingReorderIds)
        {
            foreach (long id in ids)
                _pendingReorderIds.Add(id);
        }

        int version = Interlocked.Increment(ref _reorderVersion);
        _reorderDebounce?.Cancel();
        _reorderDebounce?.Dispose();
        var cts = new CancellationTokenSource();
        _reorderDebounce = cts;
        _pendingPhotosReorder = ReorderAfterDelayAsync(version, cts.Token);
        BackgroundTask.Run(_pendingPhotosReorder, _services, "No puedo reordenar la rejilla",
            "La rejilla no se ha podido reordenar con los datos nuevos");
    }

    /// <summary>
    /// La colección abierta es aquella con la que se creó la rejilla. Su consulta va atada a esa
    /// sesión: una rejilla de una pantalla de la colección anterior que siga viva no debe consultar
    /// con la conexión ya cerrada (tarea 157).
    /// </summary>
    private bool IsOwnSession() => ReferenceEquals(_services.Session, _session);

    private async Task ReorderAfterDelayAsync(int version, CancellationToken token)
    {
        try
        {
            await ReorderDelayHook(ReorderDelay, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || _disposed || !IsOwnSession()
            || version != Volatile.Read(ref _reorderVersion))
        {
            return;
        }

        long[] pending;
        lock (_pendingReorderIds)
        {
            pending = _pendingReorderIds.ToArray();
            _pendingReorderIds.Clear();
        }

        if (pending.Length == 0 || !await NeedsReapplyAsync(pending).ConfigureAwait(true))
            return;

        // Mientras se consultaba pudo llegar otro aviso: la versión nueva manda.
        if (token.IsCancellationRequested || version != Volatile.Read(ref _reorderVersion))
            return;

        // El ancla es la foto actual; la vista la vuelve a traer a la pantalla al recibir la lista.
        ScrollAnchorId = Current?.PhotoId
            ?? Selection.FirstOrDefault()?.PhotoId
            ?? (_cells.Count > 0 ? _cells[0].PhotoId : null);
        try
        {
            await ApplyAsync(_lastFilter, null).ConfigureAwait(true);
        }
        finally
        {
            ScrollAnchorId = null;
        }
    }

    /// <summary>
    /// Decide si hay que volver a consultar con los ids acumulados. Si no están en la rejilla, se
    /// comprueba solo si ahora cumplen el filtro: una foto ajena no reordena nada.
    /// </summary>
    private async Task<bool> NeedsReapplyAsync(long[] ids)
    {
        bool inGrid = ids.Any(_cellsById.ContainsKey);
        if (inGrid)
            return SortDependsOnMutableData() || HasMutableDataFilter();

        if (!HasMutableDataFilter())
            return false;

        long[] candidates = ids.Distinct().ToArray();
        if (_lastFilter.RestrictToPhotoIds is { } restricted)
        {
            var allowed = new HashSet<long>(restricted);
            candidates = candidates.Where(allowed.Contains).ToArray();
            if (candidates.Length == 0)
                return false;
        }

        PhotoFilter probe = _lastFilter with { RestrictToPhotoIds = candidates };
        return await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => ReferenceEquals(session, _session) && _query.Count(probe) > 0)).ConfigureAwait(true);
    }

    private async Task RefreshAttributesAsync(IReadOnlyCollection<long> ids, int version)
    {
        IReadOnlyDictionary<long, PhotoSummary> summaries =
            await BackgroundTask.OffUiAsync(Dispatcher, () => ReadSummaries(ids)).ConfigureAwait(true);
        ApplyRefreshSummaries(summaries, version);
    }

    private void ApplyRefreshSummaries(IReadOnlyDictionary<long, PhotoSummary> summaries, int version)
    {
        if (version != Volatile.Read(ref _summaryVersion))
            return;
        ApplySummaries(summaries);
    }

    private IReadOnlyDictionary<long, PhotoSummary> ReadSummaries(IReadOnlyCollection<long> ids)
    {
        var wanted = new HashSet<long>(ids);
        long[] present = wanted.Where(_cellsById.ContainsKey).ToArray();
        if (present.Length == 0)
            return new Dictionary<long, PhotoSummary>();

        return _services.TryWithDatabase(session => session.Db.Catalog.GetPhotoSummaries(present))
            ?? new Dictionary<long, PhotoSummary>();
    }

    private Task<bool> RunDatabaseAsync(Action<CollectionSession> action)
    {
        if (Dispatcher is null)
            return Task.FromResult(_services.TryWithDatabase(action));

        return Task.Run(() => _services.TryWithDatabase(action));
    }

    private static string Number(int value) => value.ToString("N0", Spanish);
}
