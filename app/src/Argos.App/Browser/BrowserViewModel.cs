using System.Diagnostics;
using System.Globalization;
using Argos.App.Common;
using Argos.App.Negatives;
using Argos.App.Shell;
using Argos.Core.Negatives;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// ViewModel de la pantalla Principal (pestaña Carpetas): el árbol y el enlace de carpeta, sobre la
/// máquina compartida de rejilla, filtros, datos y vista previa (<see cref="PhotoWorkspaceViewModel"/>).
/// </summary>
public partial class BrowserViewModel : ObservableObject, IDisposable, INavigationStateSource
{
    private const string TreeWidthKey = "browser.treeWidth";
    private const double MinTreeWidth = 220;
    private const double MaxTreeWidth = 420;
    private const double DefaultTreeWidth = 288;

    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Intervalo mínimo entre recargas del navegador durante un escaneo.</summary>
    private static readonly TimeSpan ScanReloadInterval = TimeSpan.FromSeconds(3);

    private readonly AppServices _services;
    private readonly NegativesService? _negatives;
    private bool _disposed;
    private DateTime _lastScanReloadUtc = DateTime.MinValue;
    private int _lastScanProcessed = -1;
    private Task _pendingScanRefresh = Task.CompletedTask;
    private bool _syncingTree;
    private readonly LandingRecorder? _landing;

    /// <summary>Crea la pantalla Principal sobre una colección abierta.</summary>
    public BrowserViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        Workspace = new PhotoWorkspaceViewModel(services);
        Tree = new FolderTreeViewModel(services);
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
        _services.CurrentScanChanged += OnScanChanged;

        TreeWidth = LoadTreeWidth();
        if (services.Session is { } session)
            _landing = new LandingRecorder(services.LocalCache, session.RootPath, LandingRecorder.DefaultSaveDelay);

        Workspace.OpenFolderAction = (folder, photoId) =>
        {
            // Un solo cambio de filtro (vacío salvo la carpeta) apila un único paso en el historial.
            Filter.Apply(new PhotoFilter { FolderRelPath = folder, IncludeSubfolders = false });
            // El árbol es la otra mitad del ámbito de carpeta: se deja resaltada la fila abierta.
            SyncTree(new[] { folder });
            if (photoId is long id)
                Grid.SelectWhenLoaded(id);
        };
        Workspace.StateChanged += (_, _) => NavigationChanged?.Invoke(this, EventArgs.Empty);
        Workspace.SelectionChanged += (_, _) => UpdateCurrentStep();
        Workspace.SelectionChanged += (_, _) => RecordLanding();
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoWorkspaceViewModel.CanOpenSelectedFolder)
                or nameof(PhotoWorkspaceViewModel.ShowSelectedFolderAsText)
                or nameof(PhotoWorkspaceViewModel.PreviewOpen)
                or nameof(PhotoWorkspaceViewModel.ContentIndexEmpty))
                OnPropertyChanged(e.PropertyName);
        };
        Workspace.AnalyzeRequested += (_, _) => AnalyzeRequested?.Invoke(this, Tree.Root);
        Workspace.ViewerRequested += (_, _) => ViewerRequested?.Invoke(this, EventArgs.Empty);
        Workspace.Grid.FolderCoverChanged += (_, _) => BackgroundTask.Run(Tree.ReloadAsync(), services,
            "No se pudo actualizar el árbol", "El árbol de carpetas no se ha podido recargar");

        if (services.Negatives is { } negatives)
        {
            _negatives = negatives;
            negatives.Changed += OnNegativesChanged;
        }
        RefreshHeaderRoll();

        Tree.SelectedChanged += OnTreeSelectedChanged;
        Tree.FolderChanged += (_, _) => BackgroundTask.Run(Tree.ReloadAsync(), services,
            "No se pudo actualizar el árbol", "El árbol de carpetas no se ha podido recargar");
        Tree.AnalyzeRequested += (_, node) => AnalyzeRequested?.Invoke(this, node);

        // La cabecera del contenido la forman el árbol (título) y la rejilla (recuento).
        Tree.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderTreeViewModel.HeaderTitle))
                OnPropertyChanged(nameof(HeaderTitle));
        };
        Grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PhotoGridViewModel.ResultText))
                OnPropertyChanged(nameof(HeaderSubtitle));
        };
    }

    /// <summary>Máquina compartida de rejilla, filtros, datos y vista previa.</summary>
    public PhotoWorkspaceViewModel Workspace { get; }

    /// <summary>Árbol de carpetas.</summary>
    public FolderTreeViewModel Tree { get; }

    /// <summary>Rejilla de miniaturas.</summary>
    public PhotoGridViewModel Grid => Workspace.Grid;

    /// <summary>Barra de filtros y búsqueda.</summary>
    public FilterBarViewModel Filter => Workspace.Filter;

    /// <summary>Panel «Datos de la foto» (al pie de la columna de carpetas).</summary>
    public InfoPanelViewModel Info => Workspace.Info;

    /// <summary>Vista previa grande (tercera columna).</summary>
    public PreviewPanelViewModel Preview => Workspace.Preview;

    /// <summary>Cargador de miniaturas de la sesión, para las imágenes asíncronas de la vista.</summary>
    public ThumbnailLoader? Thumbs => Workspace.Thumbs;

    /// <summary>Título de la cabecera del contenido (nombre de las carpetas elegidas).</summary>
    public string HeaderTitle => Tree.HeaderTitle;

    /// <summary>Recuento de la cabecera del contenido.</summary>
    public string HeaderSubtitle => Grid.ResultText;

    /// <summary>Pastilla del carrete de la carpeta mostrada («Archivado · Fomapan 100»), o null.</summary>
    public string? HeaderRollText { get; private set; }

    /// <summary>Color del punto de la pastilla del carrete, o null.</summary>
    public string? HeaderRollColor { get; private set; }

    /// <summary>Carrete de la cabecera, para abrir su ficha.</summary>
    public RollLink? HeaderRoll { get; private set; }

    /// <summary>Abre la ficha del carrete de la cabecera.</summary>
    public void OpenHeaderRoll()
    {
        if (HeaderRoll is { } roll)
            _services.Negatives?.OpenRoll(roll.Id);
    }

    /// <summary>
    /// Abre en Negativos el carrete de la carpeta (o de su carpeta de primer nivel) y lo resalta.
    /// Devuelve false si la colección no es de negativos o la carpeta no tiene carrete.
    /// </summary>
    public bool OpenRollOfFolder(string folderRelPath)
    {
        if (_services.Negatives is not { } negatives || string.IsNullOrEmpty(folderRelPath))
            return false;
        if (negatives.RollForFolder(folderRelPath) is not { } roll)
            return false;
        negatives.OpenRoll(roll.Id);
        return true;
    }

    private void OnNegativesChanged(object? sender, EventArgs e) => RefreshHeaderRoll();

    private void RefreshHeaderRoll()
    {
        RollLink? roll = _services.Negatives?.RollForFolder(Tree.Selected?.RelPath ?? string.Empty);
        HeaderRoll = roll;
        HeaderRollText = roll is null
            ? null
            : string.IsNullOrWhiteSpace(roll.Film) ? roll.Status : $"{roll.Status} · {roll.Film}";
        HeaderRollColor = roll is null ? null : RollStatusColors.For(roll.Status);
        OnPropertyChanged(nameof(HeaderRoll));
        OnPropertyChanged(nameof(HeaderRollText));
        OnPropertyChanged(nameof(HeaderRollColor));
    }

    /// <inheritdoc />
    public event EventHandler? NavigationChanged;

    /// <inheritdoc />
    public NavigationState Capture() => new()
    {
        Screen = Screen.Browser,
        Filter = Filter.Filter,
        PhotoId = Grid.Current?.PhotoId,
    };

    /// <inheritdoc />
    public void Restore(NavigationState state)
    {
        // Filter.Apply/ClearAll reaplican la rejilla; la foto pendiente la selecciona la recarga.
        if (state.Filter is { } filter)
            Filter.Apply(filter);
        else
            Filter.ClearAll();

        // El árbol es la otra mitad del ámbito de carpeta: se dejan resaltadas las filas restauradas.
        SyncTree(FolderPathsOf(state.Filter));

        if (state.PhotoId is long photoId)
            Grid.SelectWhenLoaded(photoId);
    }

    /// <summary>
    /// Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas), en cuyo caso la
    /// recarga tras el escaneo se hace en el hilo que llama. Inyectable en pruebas.
    /// </summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>Espera a que termine la recarga disparada por el escaneo; lo usan las pruebas.</summary>
    internal Task WaitForScanRefreshAsync() => _pendingScanRefresh;

    /// <summary>Espera a que termine la lectura de la fecha de la cabecera; lo usan las pruebas.</summary>
    internal Task WaitForPreviewHeaderAsync() => Workspace.WaitForPreviewHeaderAsync();

    /// <summary>La colección se abrió en solo lectura.</summary>
    public bool IsReadOnly => Workspace.IsReadOnly;

    /// <summary>Ancho del árbol en píxeles; se guarda al soltar el divisor.</summary>
    public double TreeWidth { get; private set; } = DefaultTreeWidth;

    /// <summary>Ancho mínimo del árbol (o 264 con el panel de datos abierto).</summary>
    public double TreeMinWidth => MinTreeWidth;

    /// <summary>Ancho máximo del árbol.</summary>
    public double TreeMaxWidth => MaxTreeWidth;

    /// <summary>Ancho por omisión del árbol.</summary>
    public double TreeDefaultWidth => DefaultTreeWidth;

    /// <summary>Ancho de la columna de vista previa en píxeles; <c>0</c> = automático.</summary>
    public double PreviewWidth => Workspace.PreviewWidth;

    /// <summary>La columna de vista previa está abierta; persiste en la colección.</summary>
    public bool PreviewOpen
    {
        get => Workspace.PreviewOpen;
        set => Workspace.PreviewOpen = value;
    }

    /// <summary>true si hay una búsqueda por contenido activa pero no hay vectores analizados.</summary>
    public bool ContentIndexEmpty => Workspace.ContentIndexEmpty;

    /// <summary>Pruebas: sustituye la cuenta de vectores indexados.</summary>
    internal Func<Task<int>>? IndexedCountHook
    {
        get => Workspace.IndexedCountHook;
        set => Workspace.IndexedCountHook = value;
    }

    /// <summary>Se puede saltar a la carpeta de la selección.</summary>
    public bool CanOpenSelectedFolder => Workspace.CanOpenSelectedFolder;

    /// <summary>La carpeta se pinta como texto, sin enlace, porque ya estamos dentro de ella.</summary>
    public bool ShowSelectedFolderAsText => Workspace.ShowSelectedFolderAsText;

    /// <summary>Salta a la carpeta de la foto seleccionada.</summary>
    public IRelayCommand OpenSelectedFolderCommand => Workspace.OpenSelectedFolderCommand;

    /// <summary>El estado vacío de la búsqueda por contenido pide analizar la colección entera.</summary>
    public IRelayCommand AnalyzeContentCommand => Workspace.AnalyzeContentCommand;

    /// <summary>La vista abre el visor con la selección actual.</summary>
    public event EventHandler? ViewerRequested;

    /// <summary>La vista abre el panel de análisis con esta carpeta como ámbito.</summary>
    public event EventHandler<FolderNode>? AnalyzeRequested;

    /// <summary>Aplica el filtro actual a la rejilla (con búsqueda por contenido si procede).</summary>
    public Task ApplyCurrentAsync() => Workspace.ApplyAsync();

    /// <summary>
    /// Pone el filtro pedido desde otra pantalla y deja resaltada en el árbol su carpeta, con las que
    /// la contienen desplegadas, para que no siga marcada la que estaba abierta antes.
    /// </summary>
    internal void ApplyNavigationFilter(PhotoFilter filter)
    {
        Filter.Apply(filter);
        SyncTree(FolderPathsOf(filter));
        Tree.ExpandToSelected();
    }

    /// <summary>Vuelve a mostrar la selección actual en la vista previa (al reabrir la columna).</summary>
    public void RefreshPreview() => Workspace.RefreshPreview();

    /// <summary>Guarda el ancho del árbol al soltar el divisor (220–420 px).</summary>
    public void SaveTreeWidth(double width)
    {
        TreeWidth = Math.Clamp(width, MinTreeWidth, MaxTreeWidth);
        _services.ViewState.SetDivider(TreeWidthKey, TreeWidth);
    }

    /// <summary>Guarda el ancho de la vista previa al soltar el divisor.</summary>
    public void SavePreviewWidth(double width, double maxWidth = double.PositiveInfinity) =>
        Workspace.SavePreviewWidth(width, maxWidth);

    /// <summary>Vuelve al reparto automático (doble clic en el divisor).</summary>
    public void SetPreviewAuto() => Workspace.SetPreviewAuto();

    /// <summary>Publica el recuento o la selección de la rejilla en la barra de estado.</summary>
    internal void PublishStatus() => Workspace.PublishStatus();

    /// <summary>El árbol es la otra mitad del ámbito: al elegir fila(s) se filtra por esas carpetas.</summary>
    private void OnTreeSelectedChanged(object? sender, EventArgs e)
    {
        if (!_syncingTree)
            Filter.SetFolders(Tree.SelectedFolderPaths(), includeSubfolders: true);
        RefreshHeaderRoll();
    }

    /// <summary>
    /// Resalta una fila o varias del árbol sin que su selección vuelva a filtrar: la usa el historial
    /// y el salto a la carpeta.
    /// </summary>
    private void SyncTree(IReadOnlyList<string> relPaths)
    {
        _syncingTree = true;
        try
        {
            Tree.SelectPaths(relPaths);
        }
        finally
        {
            _syncingTree = false;
        }
    }

    /// <summary>Carpetas del filtro restaurado: las múltiples o, si no, la única, o toda la colección.</summary>
    private static IReadOnlyList<string> FolderPathsOf(PhotoFilter? filter)
    {
        if (filter is null)
            return Array.Empty<string>();
        if (filter.FolderRelPaths.Count > 0)
            return filter.FolderRelPaths;
        return filter.FolderRelPath is { Length: > 0 } path ? new[] { path } : Array.Empty<string>();
    }

    /// <summary>
    /// La foto seleccionada es parte del estado de navegación: se actualiza el paso actual (sin
    /// apilar) solo cuando el historial está en esta pantalla.
    /// </summary>
    private void UpdateCurrentStep()
    {
        if (_services.History.Current is { } current && current.Screen == Screen.Browser)
            _services.History.ReplaceCurrent(Capture());
    }

    /// <summary>
    /// Anota la pantalla de llegada: las primeras fotos de la rejilla (sin lomos) y la foto de la
    /// vista previa. Se llama al terminar de mostrar resultados y al cambiar la foto principal.
    /// </summary>
    private void RecordLanding()
    {
        if (_landing is null)
            return;

        long[] ids = Grid.Cells.Take(LocalCache.LandingGridLimit).Select(static cell => cell.PhotoId).ToArray();
        _landing.Schedule(new LandingSnapshot(ids, Grid.Current?.PhotoId));
    }

    private double LoadTreeWidth() =>
        _services.ViewState.GetDivider(TreeWidthKey) is double width
            ? Math.Clamp(width, MinTreeWidth, MaxTreeWidth)
            : DefaultTreeWidth;

    /// <summary>
    /// Mientras hay escaneo, refresca árbol y rejilla para que las fotos aparezcan según se
    /// escriben; al terminar, una última recarga deja todo al día.
    /// </summary>
    private void OnScanChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke((Action)(() => OnScanChanged(sender, e)));
            return;
        }

        var scan = _services.CurrentScan;
        if (scan is null)
        {
            _lastScanProcessed = -1;
            _lastScanReloadUtc = DateTime.MinValue;
            _pendingScanRefresh = RunScanRefreshAsync(refreshGrid: true);
            return;
        }

        if (scan.FilesProcessed <= _lastScanProcessed)
            return;
        _lastScanProcessed = scan.FilesProcessed;

        if (DateTime.UtcNow - _lastScanReloadUtc < ScanReloadInterval)
            return;
        _lastScanReloadUtc = DateTime.UtcNow;
        _pendingScanRefresh = RunScanRefreshAsync(refreshGrid: Grid.IsEmpty);
    }

    private async Task RunScanRefreshAsync(bool refreshGrid)
    {
        try
        {
            await Tree.ReloadAsync().ConfigureAwait(true);
            if (refreshGrid)
                await ApplyCurrentAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo refrescar el navegador tras el escaneo: {ex.Message}");
        }
    }

    /// <summary>
    /// Suelta la rejilla y la vista previa al descargar la vista, para que no quede ninguna instancia
    /// antigua suscrita a los avisos de la colección.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.CurrentScanChanged -= OnScanChanged;
        if (_negatives is not null)
            _negatives.Changed -= OnNegativesChanged;
        _landing?.Dispose();
        Tree.Dispose();
        Workspace.Dispose();
    }
}
