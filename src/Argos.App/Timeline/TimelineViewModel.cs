using System.Globalization;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CoreTimeline = Argos.Core.Queries.Timeline;

namespace Argos.App.Timeline;

/// <summary>Un año de la línea temporal con su densidad relativa al año con más fotos.</summary>
public sealed record YearCell(int Year, int Count, double Density);

/// <summary>Una década con fotos: total, primer y último año con fotos, y su etiqueta.</summary>
public sealed record DecadeLabel(int Decade, int Count, int FirstYear, int LastYear)
{
    /// <summary>Etiqueta de la década («Años 60», y «Años 2000» desde el año 2000).</summary>
    public string Label => DecadeLabelText(Decade);

    /// <summary>Texto de la etiqueta de una década (docs/diseno-grafico/tarea-38-linea-temporal.md §4).</summary>
    public static string DecadeLabelText(int decade) =>
        decade >= 2000 ? $"Años {decade}" : $"Años {decade % 100:00}";
}

/// <summary>
/// Línea temporal (docs/diseno-grafico/tarea-38-linea-temporal.md): la vista de Carpetas con la
/// columna izquierda sustituida por la gráfica de años en vertical. Reutiliza la rejilla y la vista
/// previa por composición (<see cref="PhotoWorkspaceViewModel"/>).
/// </summary>
public partial class TimelineViewModel : ObservableObject, INavigationStateSource, IDisposable
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Anchos de la columna de años (docs/diseno-grafico/tarea-38-linea-temporal.md §3).</summary>
    public const double MinYearsWidth = 220;
    public const double MaxYearsWidth = 480;
    public const double DefaultYearsWidth = 320;

    /// <summary>Años seguidos sin fotos a partir de los cuales se pliegan en un hueco (§4).</summary>
    private const int CollapseRun = 3;

    private const string YearsWidthKey = "timeline.yearsWidth";

    private readonly AppServices _services;
    private bool _autoSelected;
    private bool _applying;
    private bool _suppressFilterReload;
    private bool _disposed;
    private bool _photosDirty;
    private readonly PhotosChangedCoalescer _photosCoalescer = new();
    private int _reloadVersion;
    private Task _pendingPeriod = Task.CompletedTask;
    private IReadOnlyDictionary<int, int> _periodYears = new Dictionary<int, int>();
    private int _periodUndated;

    /// <summary>Espera a que termine la carga del periodo en curso; lo usan las pruebas.</summary>
    internal Task WaitForPeriodAsync() => _pendingPeriod;

    /// <summary>La pantalla está visible; oculta, solo marca los avisos como pendientes.</summary>
    internal bool IsActive { get; private set; } = System.Windows.Application.Current is null;

    /// <summary>Crea la línea temporal sobre una colección abierta.</summary>
    public TimelineViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Workspace = new PhotoWorkspaceViewModel(services)
        {
            AlwaysShowFolderLink = true,
            AutoApplyOnFilterChange = false,
        };
        Workspace.OpenFolderAction = (folder, photoId) => _services.Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPath = folder, IncludeSubfolders = false },
            SelectPhotoId = photoId,
        });
        Workspace.StateChanged += (_, _) => NavigationChanged?.Invoke(this, EventArgs.Empty);
        Workspace.SelectionChanged += (_, _) => UpdateCurrentStep();
        Workspace.ViewerRequested += (_, _) => ViewerRequested?.Invoke(this, EventArgs.Empty);
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoWorkspaceViewModel.CanOpenSelectedFolder)
                or nameof(PhotoWorkspaceViewModel.ShowSelectedFolderAsText)
                or nameof(PhotoWorkspaceViewModel.ContentIndexEmpty))
                OnPropertyChanged(e.PropertyName);
        };
        Workspace.Grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoGridViewModel.ResultText) or nameof(PhotoGridViewModel.Cells))
                OnPropertyChanged(nameof(HeaderSubtitle));
        };
        // Los chips filtran la rejilla y los recuentos de la columna: se reconstruye la lista.
        Filter.FilterChanged += (_, _) =>
        {
            if (_suppressFilterReload)
                return;
            _pendingPeriod = ReloadInternalAsync(null);
            BackgroundTask.Run(_pendingPeriod, _services,
                "No puedo aplicar el filtro", "No se ha podido filtrar la línea temporal");
        };

        // La lista de años se lee al activar la pantalla (ReloadAsync); sin ventana la cargan las pruebas.
        // En esta pestaña la rejilla empieza siempre por fecha, las más antiguas primero (tarea 92).
        Grid.Sort = PhotoSort.DateAsc;
        YearsWidth = LoadYearsWidth();
        _services.PhotosChanged += OnPhotosChanged;
    }

    /// <summary>Máquina compartida de rejilla, filtros, datos y vista previa.</summary>
    public PhotoWorkspaceViewModel Workspace { get; }

    /// <summary>Rejilla de miniaturas.</summary>
    public PhotoGridViewModel Grid => Workspace.Grid;

    /// <summary>Barra de filtros y búsqueda.</summary>
    public FilterBarViewModel Filter => Workspace.Filter;

    /// <summary>Panel «Datos de la foto».</summary>
    public InfoPanelViewModel Info => Workspace.Info;

    /// <summary>Vista previa grande.</summary>
    public PreviewPanelViewModel Preview => Workspace.Preview;

    /// <summary>Cargador de miniaturas de la sesión.</summary>
    public ThumbnailLoader? Thumbs => Workspace.Thumbs;

    /// <summary>Se puede abrir la carpeta de la selección (en Línea temporal siempre, si hay carpeta).</summary>
    public bool CanOpenSelectedFolder => Workspace.CanOpenSelectedFolder;

    /// <summary>La carpeta se pinta como texto (nunca en Línea temporal).</summary>
    public bool ShowSelectedFolderAsText => Workspace.ShowSelectedFolderAsText;

    /// <summary>Enlace de la cabecera de la vista previa para abrir la carpeta.</summary>
    public IRelayCommand OpenSelectedFolderCommand => Workspace.OpenSelectedFolderCommand;

    /// <summary>Comando «Analizar contenido» del estado vacío de la búsqueda.</summary>
    public IRelayCommand AnalyzeContentCommand => Workspace.AnalyzeContentCommand;

    /// <summary>true si hay una búsqueda por contenido activa pero sin vectores analizados.</summary>
    public bool ContentIndexEmpty => Workspace.ContentIndexEmpty;

    /// <summary>Filas de la columna de años, de arriba abajo (pasado a presente; «Sin fecha» al pie).</summary>
    public IReadOnlyList<TimelineRow> Rows { get; private set; } = Array.Empty<TimelineRow>();

    /// <summary>Filas con desplazamiento (todo menos «Sin fecha», que va fija al pie).</summary>
    public IReadOnlyList<TimelineRow> ScrollRows =>
        Rows.Where(row => row.Kind != TimelineRowKind.Undated).ToList();

    /// <summary>La fila «Sin fecha» si hay fotos sin fecha, o null.</summary>
    public TimelineRow? UndatedRow => Rows.FirstOrDefault(row => row.Kind == TimelineRowKind.Undated);

    /// <summary>Años con fotos, para los recuentos y la barra de densidad.</summary>
    public IReadOnlyList<YearCell> Years { get; private set; } = Array.Empty<YearCell>();

    /// <summary>Décadas con fotos, en orden.</summary>
    public IReadOnlyList<DecadeLabel> DecadeLabels { get; private set; } = Array.Empty<DecadeLabel>();

    /// <summary>Fotos sin fecha de foto ni de carpeta.</summary>
    public int Undated { get; private set; }

    /// <summary>Fotos con fecha.</summary>
    public int DatedCount { get; private set; }

    /// <summary>«12.840 con fecha» de la cabecera de la columna.</summary>
    public string DatedSummaryText => $"{DatedCount.ToString("N0", Spanish)} con fecha";

    /// <summary>Hay un año, una década, «sin fecha» o todas las fotos con fecha elegidos.</summary>
    public bool HasSelection => AllYearsSelected || SelectedYear is not null || SelectedDecade is not null || UndatedSelected;

    /// <summary>Título de la cabecera del contenido («1968», «Años 60», «Sin fecha»).</summary>
    public string HeaderTitle =>
        AllYearsSelected ? "Todos los años"
        : UndatedSelected ? "Sin fecha"
        : SelectedYear is int year ? year.ToString(CultureInfo.InvariantCulture)
        : SelectedDecade is int decade ? DecadeLabel.DecadeLabelText(decade)
        : string.Empty;

    /// <summary>
    /// Recuento de la cabecera del contenido (docs/diseno-grafico/tarea-38-linea-temporal.md §8):
    /// «46 fotos», «412 fotos · de 1962 a 1969», «46 fotos · en 1968», «760 fotos»; con algún chip
    /// activo añade «· x de N fotos», con N las fotos del periodo sin chips.
    /// </summary>
    public string HeaderSubtitle
    {
        get
        {
            if (!HasSelection)
                return Grid.ResultText;

            int total = PeriodTotal();
            string text = AllYearsSelected
                ? PhotosText(total)
                : UndatedSelected
                ? PhotosText(total)
                : SelectedYear is int year
                    ? PhotosText(total)
                    : SelectedDecade is int decade ? DecadePhotosText(decade, total) : string.Empty;

            if (!ChipsFilter().IsEmpty)
                text = $"{text} · {Grid.Cells.Count} de {total} fotos";
            return text;
        }
    }

    /// <summary>Hay fotos sin fecha pero ninguna fechada: el estado vacío de la columna (§11).</summary>
    public bool ShowNoDatesMessage => Years.Count == 0 && Undated > 0;

    /// <summary>Ancho de la columna de años; se guarda al soltar el divisor (220–480).</summary>
    public double YearsWidth { get; private set; } = DefaultYearsWidth;

    /// <summary>La vista abre el visor con la selección actual de la rejilla.</summary>
    public event EventHandler? ViewerRequested;

    /// <inheritdoc />
    public event EventHandler? NavigationChanged;

    /// <summary>Están elegidas todas las fotos con fecha (sin filtro de año ni década).</summary>
    [ObservableProperty]
    private bool allYearsSelected;

    /// <summary>Año seleccionado actualmente, o null.</summary>
    [ObservableProperty]
    private int? selectedYear;

    /// <summary>Década seleccionada actualmente, o null.</summary>
    [ObservableProperty]
    private int? selectedDecade;

    /// <summary>Están elegidas las fotos sin fecha.</summary>
    [ObservableProperty]
    private bool undatedSelected;

    /// <inheritdoc />
    public NavigationState Capture() => new()
    {
        Screen = Screen.Timeline,
        AllYears = AllYearsSelected,
        Year = SelectedYear,
        Decade = SelectedDecade,
        Undated = UndatedSelected,
        PhotoId = Grid.Current?.PhotoId,
        Filter = ChipsFilter(),
    };

    /// <inheritdoc />
    public void Restore(NavigationState state)
    {
        _applying = true;
        try
        {
            AllYearsSelected = state.AllYears;
            SelectedYear = state.Year;
            SelectedDecade = state.Decade;
            UndatedSelected = state.Undated;
        }
        finally
        {
            _applying = false;
        }

        if (state.Filter is { } filter)
        {
            _suppressFilterReload = true;
            try
            {
                Filter.Apply(ChipsFilterOf(filter));
            }
            finally
            {
                _suppressFilterReload = false;
            }
        }
        else
        {
            Filter.ClearAll();
        }

        _autoSelected = true;
        RefreshSelectionMarks();
        _pendingPeriod = ReloadInternalAsync(state.PhotoId);
        BackgroundTask.Run(_pendingPeriod, _services,
            "No puedo mostrar el periodo", "No se han podido cargar las fotos del periodo");
    }

    /// <summary>Recalcula años y décadas leyendo la base (lo llama la vista).</summary>
    public void Reload() => Refresh(keepPeriod: false);

    /// <summary>Igual que <see cref="Reload"/> pero fuera del hilo de interfaz.</summary>
    public Task ReloadAsync() => ReloadAsync(keepPeriod: false);

    /// <summary>Recalcula la lista; con <paramref name="keepPeriod"/> conserva el periodo elegido.</summary>
    public Task ReloadAsync(bool keepPeriod)
    {
        if (!keepPeriod)
            _autoSelected = false;
        return ReloadInternalAsync(null);
    }

    /// <summary>Reconstruye la lista con los chips actuales y aplica el periodo (y la foto pedida).</summary>
    private Task ReloadInternalAsync(long? selectPhotoId)
    {
        int version = Interlocked.Increment(ref _reloadVersion);
        return BackgroundTask.GuardAsync(
            async () =>
            {
                Snapshot snapshot = await Task.Run(() => Build(ChipsFilter())).ConfigureAwait(true);
                if (_disposed || version != Volatile.Read(ref _reloadVersion))
                    return;
                await ApplySnapshotAsync(snapshot, selectPhotoId).ConfigureAwait(true);
            },
            _services, "No puedo actualizar la línea temporal", "No he podido leer las fechas de las fotos");
    }

    private void Refresh(bool keepPeriod)
    {
        if (!keepPeriod)
            _autoSelected = false;
        _pendingPeriod = ReloadInternalAsync(null);
    }

    private async Task ApplySnapshotAsync(Snapshot snapshot, long? selectPhotoId = null, bool applyGrid = true)
    {
        Years = snapshot.Years;
        DecadeLabels = snapshot.Decades;
        Undated = snapshot.Undated;
        DatedCount = snapshot.DatedCount;
        Rows = snapshot.Rows;
        _periodYears = snapshot.PeriodYears;
        _periodUndated = snapshot.PeriodUndated;
        OnPropertyChanged(nameof(Years));
        OnPropertyChanged(nameof(DecadeLabels));
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(ScrollRows));
        OnPropertyChanged(nameof(UndatedRow));
        OnPropertyChanged(nameof(Undated));
        OnPropertyChanged(nameof(DatedCount));
        OnPropertyChanged(nameof(DatedSummaryText));
        OnPropertyChanged(nameof(ShowNoDatesMessage));

        // Al entrar sin periodo elegido, se abre la década con más fotos para no dejar la rejilla vacía.
        if (!_autoSelected && !HasSelection && DecadeLabels.Count > 0)
        {
            _autoSelected = true;
            SetSelection(null, DecadeLabels.MaxBy(label => label.Count)!.Decade, false);
        }

        RefreshSelectionMarks();
        if (applyGrid)
            await ApplyPeriodAsync(selectPhotoId).ConfigureAwait(true);
        else
            OnPropertyChanged(nameof(HeaderSubtitle));
    }

    /// <summary>Filtro base de los chips, sin el año del periodo (docs/…/tarea-38-linea-temporal.md §8).</summary>
    private PhotoFilter ChipsFilter() =>
        (Filter.Filter ?? new PhotoFilter()) with { YearFrom = null, YearTo = null, Undated = false };

    private static PhotoFilter ChipsFilterOf(PhotoFilter filter) =>
        filter with { YearFrom = null, YearTo = null, Undated = false };

    /// <summary>Carga las fotos del periodo elegido y selecciona la primera (§1.5).</summary>
    private async Task ApplyPeriodAsync(long? selectPhotoId = null)
    {
        OnPropertyChanged(nameof(HeaderTitle));

        if (!HasSelection)
        {
            await Workspace.ApplyAsync(new PhotoFilter { RestrictToPhotoIds = Array.Empty<long>() }).ConfigureAwait(true);
            ApplyNoPeriodEmptyState();
            OnPropertyChanged(nameof(HeaderSubtitle));
            return;
        }

        await Workspace.ApplyAsync(PeriodFilter(), selectPhotoId).ConfigureAwait(true);

        // La primera foto del periodo queda además seleccionada (marco), no solo actual (§1.5).
        if (selectPhotoId is null && Grid.Selection.Count == 0 && Grid.Cells.Count > 0)
            Grid.SelectSingle(Grid.Cells[0]);

        OnPropertyChanged(nameof(HeaderSubtitle));
    }

    /// <summary>Estado vacío de la rejilla cuando no hay periodo elegido (docs/…/tarea-38-linea-temporal.md §11).</summary>
    private void ApplyNoPeriodEmptyState()
    {
        if (!Grid.IsEmpty)
            return;

        if (Years.Count == 0 && Undated == 0)
        {
            Grid.EmptyTitle = "Aquí todavía no hay fotos";
            Grid.EmptyMessage = "Argos no ha encontrado imágenes en esta carpeta ni en sus subcarpetas. " +
                "Comprueba que es la carpeta correcta.";
        }
        else if (Years.Count == 0)
        {
            Grid.EmptyTitle = "Ninguna foto tiene fecha todavía";
            Grid.EmptyMessage = "Las fechas salen de la cámara o del nombre de la carpeta, por ejemplo «1989.08.11 Playa».";
        }
        else
        {
            Grid.EmptyTitle = "Elige un año o una década para ver sus fotos";
            Grid.EmptyMessage = "Haz clic en un año de la columna de la izquierda.";
        }

        Grid.EmptyHasFilters = false;
    }

    /// <summary>Filtro de la rejilla para el periodo elegido (año, década o sin fecha), con los chips.</summary>
    private PhotoFilter PeriodFilter()
    {
        PhotoFilter filter = ChipsFilter();
        if (AllYearsSelected)
        {
            // «Todos los años» son las fotos con fecha: se acota a los años con fotos del filtro
            // para dejar fuera las que no tienen fecha, sin que el usuario elija año ni década.
            if (Years.Count == 0)
                return filter with { RestrictToPhotoIds = Array.Empty<long>() };
            return filter with { YearFrom = Years[0].Year, YearTo = Years[^1].Year };
        }
        if (UndatedSelected)
            return filter with { Undated = true };
        if (SelectedYear is int year)
            return filter with { YearFrom = year, YearTo = year };
        if (SelectedDecade is int decade)
            return filter with { YearFrom = decade, YearTo = decade + 9 };
        return filter with { RestrictToPhotoIds = Array.Empty<long>() };
    }

    // ------------------------------------------------------------------ Selección

    /// <summary>Elige un año por su número.</summary>
    public Task SelectYearAsync(int year)
    {
        SetSelection(year, null, false);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        return ApplyPeriodAsync();
    }

    /// <summary>Elige todas las fotos con fecha (sin filtro de año ni década).</summary>
    public Task SelectAllYearsAsync()
    {
        SetSelection(null, null, false, allYears: true);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        return ApplyPeriodAsync();
    }

    /// <summary>Elige una década entera por su año inicial.</summary>
    public Task SelectDecadeAsync(int decade)
    {
        SetSelection(null, decade, false);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        return ApplyPeriodAsync();
    }

    /// <summary>Elige las fotos sin fecha.</summary>
    public Task SelectUndatedAsync()
    {
        SetSelection(null, null, true);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        return ApplyPeriodAsync();
    }

    /// <summary>Quita el periodo elegido (Esc).</summary>
    public Task ClearSelectionAsync()
    {
        if (!HasSelection)
            return Task.CompletedTask;

        SetSelection(null, null, false);
        NotifySelection();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        return ApplyPeriodAsync();
    }

    /// <summary>Comando: elige la fila indicada (año, cabecera de década o «Sin fecha»).</summary>
    [RelayCommand]
    private Task SelectRowAsync(TimelineRow? row) => row?.Kind switch
    {
        TimelineRowKind.Year when row.Year is int year => SelectYearAsync(year),
        TimelineRowKind.Decade when row.Decade is int decade => SelectDecadeAsync(decade),
        TimelineRowKind.Undated => SelectUndatedAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>Comando: quita el periodo elegido (Esc).</summary>
    [RelayCommand]
    private Task ClearSelection() => ClearSelectionAsync();

    /// <summary>Comando: pide las fotos sin fecha.</summary>
    [RelayCommand]
    private Task SelectUndated() => SelectUndatedAsync();

    private void SetSelection(int? year, int? decade, bool undated, bool allYears = false)
    {
        _applying = true;
        try
        {
            AllYearsSelected = allYears;
            SelectedYear = year;
            SelectedDecade = decade;
            UndatedSelected = undated;
        }
        finally
        {
            _applying = false;
        }
    }

    private void NotifySelection()
    {
        RefreshSelectionMarks();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HeaderTitle));
    }

    /// <summary>Marca las filas elegidas (placa e indicador) y las de su década.</summary>
    private void RefreshSelectionMarks()
    {
        foreach (TimelineRow row in Rows)
        {
            row.IsSelected = row.Kind switch
            {
                TimelineRowKind.Year => SelectedYear is int year && row.Year == year,
                TimelineRowKind.Decade => SelectedDecade is int decade && row.Decade == decade,
                TimelineRowKind.Undated => UndatedSelected,
                _ => false,
            };
            row.IsInSelectedDecade = SelectedDecade is int d && row.Kind == TimelineRowKind.Year
                && row.Year is int y && y / 10 * 10 == d;
        }
    }

    partial void OnSelectedYearChanged(int? value)
    {
        if (_applying)
            return;
        RefreshSelectionMarks();
    }

    partial void OnSelectedDecadeChanged(int? value)
    {
        if (_applying)
            return;
        RefreshSelectionMarks();
    }

    partial void OnUndatedSelectedChanged(bool value)
    {
        if (_applying)
            return;
        RefreshSelectionMarks();
    }

    // ------------------------------------------------------------------ Teclado (§7)

    /// <summary>↓: año con fotos siguiente (o «Sin fecha» desde el último); salta huecos y cabeceras.</summary>
    public Task MoveToNextYearAsync()
    {
        IReadOnlyList<int> years = PhotoYears();
        if (years.Count == 0)
            return Undated > 0 ? SelectUndatedAsync() : Task.CompletedTask;

        if (SelectedYear is int current)
        {
            int index = years.ToList().IndexOf(current);
            if (index >= 0 && index < years.Count - 1)
                return SelectYearAsync(years[index + 1]);
            return Undated > 0 ? SelectUndatedAsync() : Task.CompletedTask;
        }

        if (UndatedSelected)
            return Task.CompletedTask;
        if (SelectedDecade is int decade)
        {
            int first = years.FirstOrDefault(year => year / 10 * 10 == decade, -1);
            if (first >= 0)
                return SelectYearAsync(first);
        }

        return SelectYearAsync(years[0]);
    }

    /// <summary>↑: año con fotos anterior (o el último desde «Sin fecha»).</summary>
    public Task MoveToPreviousYearAsync()
    {
        IReadOnlyList<int> years = PhotoYears();
        if (years.Count == 0)
            return Task.CompletedTask;

        if (UndatedSelected)
            return SelectYearAsync(years[^1]);

        if (SelectedYear is int current)
        {
            int index = years.ToList().IndexOf(current);
            if (index > 0)
                return SelectYearAsync(years[index - 1]);
            return Task.CompletedTask;
        }

        if (SelectedDecade is int decade)
        {
            int last = years.LastOrDefault(year => year / 10 * 10 == decade, -1);
            if (last >= 0)
                return SelectYearAsync(last);
        }

        return SelectYearAsync(years[^1]);
    }

    /// <summary>←: desde un año, sube a la cabecera de su década y la elige.</summary>
    public Task MoveToDecadeAsync()
    {
        if (SelectedYear is int year)
            return SelectDecadeAsync(year / 10 * 10);
        return Task.CompletedTask;
    }

    /// <summary>→: desde una cabecera de década, entra en su primer año con fotos.</summary>
    public Task MoveIntoDecadeAsync()
    {
        if (SelectedDecade is not int decade)
            return Task.CompletedTask;

        int first = PhotoYears().FirstOrDefault(year => year / 10 * 10 == decade, -1);
        return first >= 0 ? SelectYearAsync(first) : Task.CompletedTask;
    }

    /// <summary>Inicio: primer año con fotos.</summary>
    public Task MoveToFirstAsync()
    {
        IReadOnlyList<int> years = PhotoYears();
        return years.Count > 0 ? SelectYearAsync(years[0]) : Task.CompletedTask;
    }

    /// <summary>Fin: «Sin fecha» si la hay; si no, el último año con fotos.</summary>
    public Task MoveToLastAsync()
    {
        if (Undated > 0)
            return SelectUndatedAsync();
        IReadOnlyList<int> years = PhotoYears();
        return years.Count > 0 ? SelectYearAsync(years[^1]) : Task.CompletedTask;
    }

    /// <summary>Re Pág: cabecera de la década anterior.</summary>
    public Task MoveToPreviousDecadeAsync()
    {
        IReadOnlyList<int> decades = DecadeLabels.Select(label => label.Decade).ToList();
        if (decades.Count == 0)
            return Task.CompletedTask;

        int current = SelectedDecade ?? (SelectedYear is int year ? year / 10 * 10 : decades[0]);
        int index = decades.ToList().FindIndex(decade => decade < current);
        int target = index < 0 ? decades[0] : decades[index];
        return SelectDecadeAsync(target);
    }

    /// <summary>Av Pág: cabecera de la década siguiente.</summary>
    public Task MoveToNextDecadeAsync()
    {
        IReadOnlyList<int> decades = DecadeLabels.Select(label => label.Decade).ToList();
        if (decades.Count == 0)
            return Task.CompletedTask;

        int current = SelectedDecade ?? (SelectedYear is int year ? year / 10 * 10 : decades[^1]);
        int index = decades.ToList().FindLastIndex(decade => decade > current);
        int target = index < 0 ? decades[^1] : decades[index];
        return SelectDecadeAsync(target);
    }

    /// <summary>Años con fotos, ascendentes.</summary>
    private IReadOnlyList<int> PhotoYears() => Years.Where(cell => cell.Count > 0).Select(cell => cell.Year).ToList();

    // ------------------------------------------------------------------ Construcción

    private Snapshot Build(PhotoFilter chips)
    {
        Snapshot? snapshot = _services.TryWithDatabase(session =>
        {
            var timeline = new CoreTimeline(session.Db);
            IReadOnlyList<YearBucket> buckets = timeline.Years(chips);
            int undated = timeline.Undated(chips);
            int dated = buckets.Sum(bucket => bucket.Count);
            // Recuentos del periodo sin chips: el «N» de «· x de N fotos» de la cabecera (§8).
            bool hasChips = !chips.IsEmpty;
            IReadOnlyList<YearBucket> all = hasChips ? timeline.Years(new PhotoFilter()) : buckets;
            int undatedAll = hasChips ? timeline.Undated(new PhotoFilter()) : undated;
            var periodYears = all.ToDictionary(bucket => bucket.Year, bucket => bucket.Count);

            if (buckets.Count == 0)
            {
                return new Snapshot(Array.Empty<YearCell>(), Array.Empty<DecadeLabel>(), Array.Empty<TimelineRow>(),
                    undated, dated, periodYears, undatedAll);
            }

            int max = buckets.Max(bucket => bucket.Count);
            var counts = buckets.ToDictionary(bucket => bucket.Year, bucket => bucket.Count);
            int firstYear = buckets[0].Year;
            int lastYear = buckets[^1].Year;
            int firstDecade = firstYear / 10 * 10;
            int lastDecade = lastYear / 10 * 10;

            var years = new List<YearCell>();
            var decades = new List<DecadeLabel>();
            var rows = new List<TimelineRow>();
            bool firstRow = true;

            for (int decade = firstDecade; decade <= lastDecade; decade += 10)
            {
                // La lista empieza en el primer año con fotos y acaba en el último: nada de filas
                // «sin fotos» antes del primero ni años vacíos tras el último.
                int rangeStart = Math.Max(decade, firstYear);
                int rangeEnd = Math.Min(decade + 9, lastYear);
                int total = 0;
                int firstInDecade = -1;
                int lastInDecade = -1;
                for (int year = rangeStart; year <= rangeEnd; year++)
                {
                    if (!counts.TryGetValue(year, out int value) || value == 0)
                        continue;
                    total += value;
                    if (firstInDecade < 0)
                        firstInDecade = year;
                    lastInDecade = year;
                }

                if (total == 0)
                {
                    rows.Add(new TimelineRow
                    {
                        Kind = TimelineRowKind.EmptyDecade,
                        DecadeText = $"{DecadeLabel.DecadeLabelText(decade)} · sin fotos",
                        TopGap = !firstRow,
                    });
                    firstRow = false;
                    continue;
                }

                decades.Add(new DecadeLabel(decade, total, firstInDecade, lastInDecade));
                rows.Add(new TimelineRow
                {
                    Kind = TimelineRowKind.Decade,
                    Decade = decade,
                    DecadeText = DecadeLabel.DecadeLabelText(decade),
                    Count = total,
                    TopGap = !firstRow,
                });
                firstRow = false;

                int cursor = rangeStart;
                while (cursor <= rangeEnd)
                {
                    int count = counts.TryGetValue(cursor, out int value) ? value : 0;
                    if (count > 0)
                    {
                        years.Add(new YearCell(cursor, count, max > 0 ? (double)count / max : 0));
                        rows.Add(new TimelineRow
                        {
                            Kind = TimelineRowKind.Year,
                            Year = cursor,
                            YearText = cursor.ToString(CultureInfo.InvariantCulture),
                            Count = count,
                            Density = max > 0 ? (double)count / max : 0,
                        });
                        cursor++;
                        continue;
                    }

                    // Racha de años sin fotos: se pliega desde CollapseRun.
                    int runStart = cursor;
                    while (cursor <= rangeEnd && !counts.ContainsKey(cursor))
                        cursor++;
                    int runEnd = cursor - 1;
                    if (runEnd - runStart + 1 >= CollapseRun)
                    {
                        rows.Add(new TimelineRow
                        {
                            Kind = TimelineRowKind.Gap,
                            GapText = $"{runStart}\u2009\u2013\u2009{runEnd} · sin fotos",
                        });
                    }
                    else
                    {
                        for (int year = runStart; year <= runEnd; year++)
                        {
                            rows.Add(new TimelineRow
                            {
                                Kind = TimelineRowKind.EmptyYear,
                                YearText = year.ToString(CultureInfo.InvariantCulture),
                            });
                        }
                    }
                }
            }

            if (undated > 0)
            {
                rows.Add(new TimelineRow
                {
                    Kind = TimelineRowKind.Undated,
                    YearText = "Sin fecha",
                    Count = undated,
                });
            }

            return new Snapshot(years, decades, rows, undated, dated, periodYears, undatedAll);
        });

        return snapshot ?? new Snapshot(
            Array.Empty<YearCell>(), Array.Empty<DecadeLabel>(), Array.Empty<TimelineRow>(), 0, 0,
            new Dictionary<int, int>(), 0);
    }

    // ------------------------------------------------------------------ Ancho, historial y estado

    /// <summary>Guarda el ancho de la columna de años al soltar el divisor (220–480).</summary>
    public void SaveYearsWidth(double width)
    {
        YearsWidth = Math.Clamp(width, MinYearsWidth, MaxYearsWidth);
        _services.ViewState.SetDivider(YearsWidthKey, YearsWidth);
    }

    /// <summary>Vuelve al ancho normal (320) al hacer doble clic en el divisor.</summary>
    public void ResetYearsWidth()
    {
        YearsWidth = DefaultYearsWidth;
        _services.ViewState.SetDivider(YearsWidthKey, 0);
    }

    private double LoadYearsWidth() =>
        _services.ViewState.GetDivider(YearsWidthKey) is double width && width > 0
            ? Math.Clamp(width, MinYearsWidth, MaxYearsWidth)
            : DefaultYearsWidth;

    /// <summary>La foto seleccionada es parte del paso actual del historial (sin apilar).</summary>
    private void UpdateCurrentStep()
    {
        if (_services.History.Current is { } current && current.Screen == Screen.Timeline)
            _services.History.ReplaceCurrent(Capture());
    }

    /// <summary>Fotos del periodo elegido sin los chips: el «N» de «· x de N fotos».</summary>
    private int PeriodTotal()
    {
        if (AllYearsSelected)
            return _periodYears.Values.Sum();
        if (UndatedSelected)
            return _periodUndated;
        if (SelectedYear is int year)
            return _periodYears.GetValueOrDefault(year);
        if (SelectedDecade is int decade)
        {
            int total = 0;
            for (int item = decade; item <= decade + 9; item++)
                total += _periodYears.GetValueOrDefault(item);
            return total;
        }

        return 0;
    }

    private static string PhotosText(int count) =>
        count == 1 ? "1 foto" : $"{count.ToString("N0", Spanish)} fotos";

    /// <summary>«412 fotos · de 1962 a 1969» o «46 fotos · en 1968» si la década tiene un solo año (§8).</summary>
    private string DecadePhotosText(int decade, int total)
    {
        DecadeLabel? label = DecadeLabels.FirstOrDefault(item => item.Decade == decade);
        int first = label?.FirstYear ?? decade;
        int last = label?.LastYear ?? decade;
        string span = first == last ? $"en {first}" : $"de {first} a {last}";
        return $"{PhotosText(total)} · {span}";
    }

    /// <summary>Suelta la rejilla y la vista previa al descargar la pantalla.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Interlocked.Increment(ref _reloadVersion);
        _services.PhotosChanged -= OnPhotosChanged;
        _photosCoalescer.Dispose();
        Workspace.Dispose();
    }

    /// <summary>La vista avisa de que la pantalla se muestra u oculta; al mostrarse rehace lo pendiente.</summary>
    internal bool SetActive(bool active)
    {
        IsActive = active;
        if (!active || !_photosDirty)
            return false;

        _photosDirty = false;
        _pendingPeriod = ReloadAsync(keepPeriod: true);
        BackgroundTask.Run(_pendingPeriod, _services, "No puedo actualizar la línea temporal",
            "No se han podido releer las fechas de las fotos");
        return true;
    }

    /// <summary>
    /// Las fechas nuevas pueden mover fotos de año: se rehace el histograma y el periodo elegido,
    /// conservando la selección. El aviso puede llegar de un hilo de fondo.
    /// </summary>
    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids) =>
        _services.Post(() =>
        {
            if (_disposed)
                return;

            _photosDirty = true;
            if (!IsActive)
                return;

            // La rejilla ya se reordena sola con el mismo filtro de fechas; aquí basta con rehacer
            // el histograma y los recuentos, sin volver a aplicar el periodo.
            _photosCoalescer.Schedule(async () =>
            {
                if (_disposed || !IsActive)
                    return;

                _photosDirty = false;
                _pendingPeriod = RefreshCountsAsync();
                await _pendingPeriod.ConfigureAwait(true);
            });
            _pendingPeriod = _photosCoalescer.Pending;
            BackgroundTask.Run(_pendingPeriod, _services, "No puedo actualizar la línea temporal",
                "No se han podido releer las fechas de las fotos");
        });

    private Task RefreshCountsAsync()
    {
        int version = Interlocked.Increment(ref _reloadVersion);
        return BackgroundTask.GuardAsync(
            async () =>
            {
                Snapshot snapshot = await Task.Run(() => Build(ChipsFilter())).ConfigureAwait(true);
                if (_disposed || version != Volatile.Read(ref _reloadVersion))
                    return;
                await ApplySnapshotAsync(snapshot, applyGrid: false).ConfigureAwait(true);
            },
            _services, "No puedo actualizar la línea temporal", "No he podido leer las fechas de las fotos");
    }

    /// <summary>Estado recién leído de la base, listo para aplicar en el hilo de interfaz.</summary>
    private sealed record Snapshot(
        IReadOnlyList<YearCell> Years,
        IReadOnlyList<DecadeLabel> Decades,
        IReadOnlyList<TimelineRow> Rows,
        int Undated,
        int DatedCount,
        IReadOnlyDictionary<int, int> PeriodYears,
        int PeriodUndated);
}
