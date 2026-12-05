using System.Diagnostics;
using System.Globalization;
using Argos.App.Audio;
using Argos.App.Shell;
using Argos.Core.Dates;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Search;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// Máquina compartida de la rejilla y la vista previa (docs/diseno-grafico/tarea-38-linea-temporal.md
/// §9): rejilla, barra de filtros, panel de datos y vista previa, con el cableado de selección,
/// cabecera de la vista previa, barra de estado y búsqueda por contenido. Carpetas y Línea temporal
/// la componen cada una con su instancia; la columna izquierda y el árbol/lista de años son de cada
/// pantalla.
/// </summary>
public partial class PhotoWorkspaceViewModel : ObservableObject, IDisposable
{
    private const string PreviewWidthKey = "browser.previewWidth";
    private const double MinPreviewWidth = 320;

    /// <summary>Fotos de la primera pantalla cuyas miniaturas se precalientan en lote al aplicar un filtro.</summary>
    private const int PrewarmBatch = 240;

    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private bool _disposed;
    private int _previewHeaderToken;
    private Task _pendingPreviewHeader = Task.CompletedTask;

    /// <summary>
    /// Crea la rejilla, los filtros, el panel de datos y la vista previa de una pantalla.
    /// <paramref name="previewOpenKey"/> y <paramref name="previewOpenByDefault"/>: ver <see cref="PreviewPanelViewModel"/>.
    /// </summary>
    public PhotoWorkspaceViewModel(AppServices services,
        string previewOpenKey = PreviewPanelViewModel.DefaultOpenKey, bool previewOpenByDefault = true)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _services = services;

        Grid = new PhotoGridViewModel(services);
        Filter = new FilterBarViewModel(services);
        Info = new InfoPanelViewModel(services);
        Preview = new PreviewPanelViewModel(services, previewOpenKey, previewOpenByDefault);
        Audio = new AudioStripViewModel(services, services.Playback);
        Dispatcher = System.Windows.Application.Current?.Dispatcher;

        try
        {
            Thumbs = services.Session is null ? null : services.Thumbs;
        }
        catch (InvalidOperationException)
        {
            Thumbs = null;
        }

        PreviewWidth = LoadPreviewWidth();
        Info.PropertyChanged += (_, e) =>
        {
            // El panel de datos, al desplegarse, lee la selección actual; plegado no lee nada.
            if (e.PropertyName == nameof(InfoPanelViewModel.IsDataOpen) && Info.IsDataOpen)
                Info.Show(Grid.EffectiveIds());
        };
        Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewPanelViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(PreviewOpen));
                if (Preview.IsOpen)
                    RefreshPreview();
            }
            else if (e.PropertyName is nameof(PreviewPanelViewModel.FolderName)
                or nameof(PreviewPanelViewModel.FolderRelPath))
            {
                RefreshFolderCommand();
            }
        };
        Filter.FilterChanged += (_, _) =>
        {
            if (AutoApplyOnFilterChange)
                BackgroundTask.Run(ApplyAsync(), _services,
                    "No puedo aplicar el filtro", "No se ha podido aplicar el filtro");
        };
        // Cada cambio de filtro o búsqueda es un paso de navegación propio (§14.4/tarea 27).
        Filter.FilterChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        // El enlace a la carpeta depende del filtro: cambia el filtro, cambia lo que muestra la rejilla.
        Filter.FilterChanged += (_, _) => RefreshFolderCommand();
        Grid.SelectionChanged += (_, _) => OnSelectionChanged();
        // Las notas llegan después del cambio de foto: el panel se muestra u oculta al llegar (tarea 138).
        Audio.FirstNoteArrived += (_, _) => IsAudioOpen = true;
        Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioStripViewModel.HasNotes))
                OnPropertyChanged(nameof(IsAudioVisible));
        };
        Info.ListenRequested += (_, photoId) => BackgroundTask.Run(OpenAudioAsync(photoId), _services,
            "No puedo abrir las notas de audio", "El reproductor de notas no se ha podido abrir");
        Grid.OpenViewerRequested += (_, _) => ViewerRequested?.Invoke(this, EventArgs.Empty);
        Grid.MoreLikeThisRequested += (_, photoId) => BackgroundTask.Run(MoreLikeThisAsync(photoId), _services,
            "No puedo buscar fotos parecidas", "La búsqueda de parecidas ha fallado");
    }

    /// <summary>Servicios de la colección abierta.</summary>
    public AppServices Services { get; }

    /// <summary>Rejilla de miniaturas.</summary>
    public PhotoGridViewModel Grid { get; }

    /// <summary>Barra de filtros y búsqueda.</summary>
    public FilterBarViewModel Filter { get; }

    /// <summary>Panel «Datos de la foto» (al pie de la columna izquierda).</summary>
    public InfoPanelViewModel Info { get; }

    /// <summary>Vista previa grande (tercera columna).</summary>
    public PreviewPanelViewModel Preview { get; }

    /// <summary>Reproductor de notas de audio bajo la vista previa.</summary>
    public AudioStripViewModel Audio { get; }

    /// <summary>El reproductor de notas está desplegado para la foto seleccionada.</summary>
    public bool IsAudioVisible => IsAudioOpen && Audio.HasNotes;

    private bool _isAudioOpen;

    /// <summary>El usuario dejó abierto el reproductor; se recuerda aunque la foto no tenga notas.</summary>
    public bool IsAudioOpen
    {
        get => _isAudioOpen;
        set
        {
            if (_isAudioOpen == value)
                return;
            _isAudioOpen = value;
            OnPropertyChanged(nameof(IsAudioOpen));
            OnPropertyChanged(nameof(IsAudioVisible));
        }
    }

    /// <summary>Cargador de miniaturas de la sesión, para las imágenes asíncronas de la vista.</summary>
    public ThumbnailLoader? Thumbs { get; }

    /// <summary>Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas).</summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>La colección se abrió en solo lectura.</summary>
    public bool IsReadOnly => _services.Session?.ReadOnly ?? true;

    /// <summary>La vista abre el visor con la selección actual de la rejilla.</summary>
    public event EventHandler? ViewerRequested;

    /// <summary>El estado vacío de la búsqueda por contenido pide analizar la colección.</summary>
    public event EventHandler? AnalyzeRequested;

    /// <summary>Cambió el filtro: la pantalla apila un paso de historial y actualiza su cabecera.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Cambió la selección de la rejilla (para actualizar el paso actual del historial).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>
    /// Enlace a la carpeta de la vista previa: la pantalla decide qué hacer (Carpetas filtra; Línea
    /// temporal salta a Carpetas). Si no se fija, el enlace no hace nada.
    /// </summary>
    public Action<string, long?>? OpenFolderAction { get; set; }

    /// <summary>La línea temporal enseña siempre el enlace de carpeta; Carpetas lo oculta si ya está dentro.</summary>
    public bool AlwaysShowFolderLink { get; set; }

    /// <summary>
    /// La pantalla aplica el filtro a la rejilla por su cuenta (la línea temporal lo combina con su
    /// periodo). Carpetas lo deja a true.
    /// </summary>
    public bool AutoApplyOnFilterChange { get; set; } = true;

    /// <summary>true si hay una búsqueda por contenido activa pero no hay vectores analizados.</summary>
    [ObservableProperty]
    private bool contentIndexEmpty;

    /// <summary>Pruebas: sustituye la cuenta de vectores indexados.</summary>
    internal Func<Task<int>>? IndexedCountHook { get; set; }

    /// <summary>Ancho de la columna de vista previa; <c>0</c> = automático.</summary>
    public double PreviewWidth { get; private set; }

    /// <summary>La columna de vista previa está abierta; persiste en la colección.</summary>
    public bool PreviewOpen
    {
        get => Preview.IsOpen;
        set
        {
            if (Preview.IsOpen != value)
                Preview.IsOpen = value;
        }
    }

    /// <summary>Espera a que termine la lectura de la fecha de la cabecera; lo usan las pruebas.</summary>
    internal Task WaitForPreviewHeaderAsync() => _pendingPreviewHeader;

    /// <summary>
    /// Se puede saltar a la carpeta de la selección: hay una carpeta común y (en Carpetas) la rejilla
    /// no muestra ya exactamente esa carpeta sola. La línea temporal enseña siempre el enlace.
    /// </summary>
    public bool CanOpenSelectedFolder =>
        Preview.FolderRelPath is { Length: > 0 } folder &&
        (AlwaysShowFolderLink || !ShowsThatFolderAlone(folder));

    /// <summary>La carpeta se pinta como texto, sin enlace, porque ya estamos dentro de ella (§14.5).</summary>
    public bool ShowSelectedFolderAsText => Preview.FolderName is not null && !CanOpenSelectedFolder;

    /// <summary>Aplica el filtro actual a la rejilla (con búsqueda por contenido si procede).</summary>
    public async Task ApplyAsync(PhotoFilter? baseFilter = null, long? selectPhotoId = null)
    {
        if (_services.Session is null)
            return;

        if (selectPhotoId is long pending)
            Grid.SelectWhenLoaded(pending);

        PhotoFilter filter = baseFilter ?? Filter.Filter;
        try
        {
            if (Filter.SimilarPhotoId is long similarId)
            {
                ContentIndexEmpty = false;
                Filter.SetContentError(null);
                IReadOnlyList<ContentHit> hits = await GetContentSearch().SimilarToPhotoAsync(similarId).ConfigureAwait(true);
                await Grid.ApplyAsync(filter, hits).ConfigureAwait(true);
            }
            else if (Filter.ContentQuery is { Length: > 0 } query)
            {
                int indexed = IndexedCountHook is { } hook
                    ? await hook().ConfigureAwait(true)
                    : await GetContentSearch().IndexedCountAsync().ConfigureAwait(true);
                if (indexed == 0)
                {
                    ContentIndexEmpty = true;
                    Filter.SetContentError(null);
                    Grid.ShowContentIndexEmpty();
                    return;
                }

                ContentIndexEmpty = false;
                Filter.SetContentError(null);
                IReadOnlyList<ContentHit> hits = await GetContentSearch().SearchAsync(query).ConfigureAwait(true);
                await Grid.ApplyAsync(filter, hits).ConfigureAwait(true);
            }
            else
            {
                ContentIndexEmpty = false;
                Filter.SetContentError(null);
                await Grid.ApplyAsync(filter).ConfigureAwait(true);
            }

            PrewarmThumbnails();
        }
        catch (Exception ex) when (ex is EngineUnavailableException or EngineRequestException)
        {
            Filter.SetContentError("La búsqueda por contenido no está disponible ahora mismo.");
            _services.Dialogs.Toast("La búsqueda por contenido no está disponible ahora mismo.");
            Trace.TraceWarning($"No puedo buscar por contenido: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo aplicar el filtro", ex.Message);
            Trace.TraceWarning($"No puedo aplicar el filtro: {ex.Message}");
        }
    }

    /// <summary>El estado vacío de la búsqueda por contenido pide analizar la colección entera.</summary>
    [RelayCommand]
    private void AnalyzeContent() => AnalyzeRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Guarda el ancho de la vista previa al soltar el divisor.</summary>
    public void SavePreviewWidth(double width, double maxWidth = double.PositiveInfinity)
    {
        double clamped = Math.Max(MinPreviewWidth, width);
        if (maxWidth > MinPreviewWidth)
            clamped = Math.Min(clamped, maxWidth);
        PreviewWidth = clamped;
        _services.ViewState.SetDivider(PreviewWidthKey, PreviewWidth);
    }

    /// <summary>Vuelve al reparto automático (doble clic en el divisor).</summary>
    public void SetPreviewAuto()
    {
        PreviewWidth = 0;
        _services.ViewState.SetDivider(PreviewWidthKey, 0);
    }

    /// <summary>Vuelve a mostrar la selección actual en la vista previa (al reabrir la columna).</summary>
    public void RefreshPreview() => RefreshPreview(Grid.EffectiveIds());

    /// <summary>Publica el recuento o la selección de la rejilla en la barra de estado.</summary>
    public void PublishStatus()
    {
        int selected = Grid.Selection.Count;
        _services.SetScreenStatus(selected > 0
            ? selected == 1 ? "1 seleccionada" : $"{selected} seleccionadas"
            : Grid.ResultText);
    }

    /// <summary>Suelta la rejilla y la vista previa al descargar la pantalla.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Info.Dispose();
        Preview.Dispose();
        Audio.Dispose();
        Grid.Dispose();
    }

    /// <summary>Enlace de carpeta: delega en la pantalla (Carpetas filtra, Línea temporal salta a Carpetas).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenSelectedFolder))]
    private void OpenSelectedFolder()
    {
        if (Preview.FolderRelPath is { Length: > 0 } folder)
            OpenFolderAction?.Invoke(folder, Grid.Current?.PhotoId);
    }

    /// <summary>Avisa de que cambiaron los datos del enlace a la carpeta de la cabecera.</summary>
    private void RefreshFolderCommand()
    {
        OnPropertyChanged(nameof(CanOpenSelectedFolder));
        OnPropertyChanged(nameof(ShowSelectedFolderAsText));
        OpenSelectedFolderCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Al cambiar la selección: el panel de datos solo lee si está desplegado; la vista previa sigue.</summary>
    private void OnSelectionChanged()
    {
        IReadOnlyList<long> ids = Grid.EffectiveIds();
        if (Info.IsDataOpen)
            Info.Show(ids);
        RefreshPreview(ids);
        SyncAudio(ids);
        PublishStatus();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Al cambiar de foto carga sus notas y para la anterior con fundido. Se cargan también con el
    /// reproductor cerrado: el botón de notas de la vista previa depende de ellas, y sin cargarlas
    /// la foto salía «Sin notas» hasta pulsar el micrófono de la miniatura (tarea 138). Solo suena
    /// sola con el reproductor abierto y el ajuste activo.
    /// </summary>
    private void SyncAudio(IReadOnlyList<long> ids)
    {
        long? photoId = ids.Count == 1 ? ids[0] : null;
        // Modo de notas (tarea 166, sustituye a la 141): activado, sigue activado al cambiar de foto
        // y el reproductor sale en cada foto con notas y se oculta en las que no tienen; solo el
        // micrófono lo apaga.
        if (photoId is not long id)
        {
            _ = Audio.OpenPhoto(0);
            OnPropertyChanged(nameof(IsAudioVisible));
            return;
        }

        bool play = IsAudioOpen && _services.Settings.PlayAudioWhenOpeningPhoto;
        BackgroundTask.Run(Audio.OpenPhoto(id, playFirst: play),
            _services, "No puedo cargar las notas de audio", "Las notas de la foto no se han podido cargar");
        OnPropertyChanged(nameof(IsAudioVisible));
    }

    /// <summary>Botón de notas de la vista previa y atajo A.</summary>
    public void ToggleAudio()
    {
        if (Grid.EffectiveIds() is not { Count: 1 } ids)
            return;

        // Se activa solo en una foto con notas; apagar se puede siempre (tarea 166).
        if (!IsAudioOpen && !PhotoHasAudio(ids[0]))
            return;

        IsAudioOpen = !IsAudioOpen;
        if (!IsAudioOpen)
        {
            _services.Playback.Stop();
            OnPropertyChanged(nameof(IsAudioVisible));
            return;
        }

        BackgroundTask.Run(Audio.OpenPhoto(ids[0], playFirst: _services.Settings.PlayAudioWhenOpeningPhoto),
            _services, "No puedo cargar las notas de audio", "Las notas de la foto no se han podido cargar");
        OnPropertyChanged(nameof(IsAudioVisible));
    }

    /// <summary>La foto tiene notas, según el resumen de su miniatura (al momento, sin esperar a la carga).</summary>
    private bool PhotoHasAudio(long photoId) =>
        Grid.Cells.FirstOrDefault(cell => cell.PhotoId == photoId)?.HasAudio == true;

    private async Task OpenAudioAsync(long photoId)
    {
        IsAudioOpen = true;
        await Audio.OpenPhoto(photoId, playFirst: _services.Settings.PlayAudioWhenOpeningPhoto).ConfigureAwait(true);
        OnPropertyChanged(nameof(IsAudioVisible));
    }

    private void RefreshPreview(IReadOnlyList<long> ids)
    {
        if (!Preview.IsOpen)
        {
            RefreshFolderCommand();
            return;
        }

        // La carpeta viene de la rejilla (la consulta ya la lee); solo la fecha necesita el catálogo.
        IReadOnlyList<PhotoCell> cells = SelectedCells(ids);
        Preview.Show(cells.Select(ToTileItem).ToArray());
        RefreshFolderCommand();

        int token = Interlocked.Increment(ref _previewHeaderToken);
        _pendingPreviewHeader = LoadPreviewHeaderAsync(cells, token);
    }

    /// <summary>Celdas de la selección, en orden de la rejilla.</summary>
    private IReadOnlyList<PhotoCell> SelectedCells(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
            return Array.Empty<PhotoCell>();

        var wanted = new HashSet<long>(ids);
        var cells = new List<PhotoCell>(ids.Count);
        foreach (PhotoCell cell in Grid.Cells)
        {
            if (wanted.Contains(cell.PhotoId))
                cells.Add(cell);
        }

        return cells;
    }

    private static PreviewItem ToTileItem(PhotoCell cell) => new(cell.PhotoId, cell.FileName)
    {
        FolderRelPath = string.IsNullOrEmpty(cell.FolderRelPath) ? null : cell.FolderRelPath,
        FolderName = string.IsNullOrEmpty(cell.FolderRelPath) ? null : RelPath.FileName(cell.FolderRelPath),
    };

    /// <summary>Completa la cabecera con la fecha efectiva, leída fuera del hilo de interfaz.</summary>
    private async Task LoadPreviewHeaderAsync(IReadOnlyList<PhotoCell> cells, int token)
    {
        if (cells.Count == 0)
            return;

        long[] ids = cells.Select(cell => cell.PhotoId).ToArray();
        IReadOnlyDictionary<long, string?>? taken = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => session.Db.Catalog.GetTakenByIds(ids))).ConfigureAwait(true);
        if (taken is null || token != Volatile.Read(ref _previewHeaderToken))
            return;

        var items = new List<PreviewItem>(cells.Count);
        foreach (PhotoCell cell in cells)
        {
            string? dateText = EffectiveDate
                .Resolve(taken.GetValueOrDefault(cell.PhotoId), cell.FolderRelPath)
                ?.ToText(Spanish);

            items.Add(new PreviewItem(cell.PhotoId, cell.FileName)
            {
                FolderRelPath = string.IsNullOrEmpty(cell.FolderRelPath) ? null : cell.FolderRelPath,
                FolderName = string.IsNullOrEmpty(cell.FolderRelPath) ? null : RelPath.FileName(cell.FolderRelPath),
                DateText = dateText,
            });
        }

        Preview.SetHeader(items);
    }

    /// <summary>
    /// La rejilla muestra exactamente esa carpeta sola: sin subcarpetas, sin selección múltiple y
    /// sin ningún otro filtro ni búsqueda activa.
    /// </summary>
    private bool ShowsThatFolderAlone(string folder)
    {
        PhotoFilter filter = Filter.Filter;
        return filter.FolderRelPaths.Count <= 1
            && !filter.IncludeSubfolders
            && string.Equals(filter.FolderRelPath, folder, StringComparison.Ordinal)
            && filter.PersonIds.Count == 0
            && filter.MinRating is null
            && filter.Picks.Count == 0
            && filter.Colors.Count == 0
            && filter.YearFrom is null
            && filter.YearTo is null
            && filter.PlaceId is null
            && !filter.Undated
            && filter.HasUnnamedFaces is null
            && filter.HasNote is null
            && filter.HasAudio is null
            && string.IsNullOrWhiteSpace(filter.Text)
            && filter.RestrictToPhotoIds is null
            && !filter.IncludeMissing
            && Filter.ContentQuery is null
            && Filter.SimilarPhotoId is null;
    }

    private ContentSearch GetContentSearch() => _services.SharedContentSearch
        ?? throw new InvalidOperationException("La búsqueda por contenido necesita una colección abierta.");

    /// <summary>Precalienta en lote las miniaturas de la primera pantalla al aplicar un filtro.</summary>
    private void PrewarmThumbnails()
    {
        if (Thumbs is null || Grid.Cells.Count == 0)
            return;

        long[] ids = Grid.Cells.Take(PrewarmBatch).Select(static cell => cell.PhotoId).ToArray();
        Thumbs.RequestMany(ids, static _ => { });
    }

    private double LoadPreviewWidth() =>
        _services.ViewState.GetDivider(PreviewWidthKey) is double width && width >= MinPreviewWidth
            ? width
            : 0;

    /// <summary>«Más como esta»: añade el chip de parecidas; su cambio de filtro dispara la búsqueda.</summary>
    private Task MoreLikeThisAsync(long photoId)
    {
        if (_services.Session is null)
            return Task.CompletedTask;

        string? label = Grid.Cells.FirstOrDefault(cell => cell.PhotoId == photoId)?.FileName
            ?? _services.TryWithDatabase(session => session.Db.Catalog.GetPhoto(photoId)?.FileName);
        Filter.SetSimilarTo(photoId, label ?? "esta foto");
        return Task.CompletedTask;
    }
}
