using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Home;
using Argos.App.Shell;
using Argos.App.Timeline;
using Argos.Core.Collections;
using Argos.Core.Dates;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.People;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CoreTimeline = Argos.Core.Queries.Timeline;

namespace Argos.App.People;

/// <summary>Persona que aparece junto a otra, con su retrato (docs/DISENO.md §8.4).</summary>
public sealed partial class CoPersonCard : ObservableObject
{
    /// <summary>Crea la fila de «aparece con».</summary>
    public CoPersonCard(long personId, string name, int sharedPhotos, BitmapSource? portrait)
    {
        PersonId = personId;
        Name = name;
        SharedPhotos = sharedPhotos;
        Portrait = portrait;
    }

    /// <summary>Identificador de la persona.</summary>
    public long PersonId { get; }

    /// <summary>Nombre de la persona.</summary>
    public string Name { get; }

    /// <summary>Fotos en que aparecen las dos.</summary>
    public int SharedPhotos { get; }

    /// <summary>Recorte de su retrato, o null.</summary>
    public BitmapSource? Portrait { get; }

    /// <summary>«214 fotos juntos» o «1 foto juntos».</summary>
    public string SharedText => SharedPhotos == 1 ? "1 foto juntos" : $"{SharedPhotos} fotos juntos";

    /// <summary>Recuento sin la palabra («214»), como en la fila de la ficha.</summary>
    public string CountText => SharedPhotos.ToString("N0", SpanishCulture);

    /// <summary>Iniciales para el hueco del retrato (§8.4).</summary>
    public string Initials => PersonCard.BuildInitials(Name);

    /// <summary>La persona está marcada como chip en la barra de filtros.</summary>
    [ObservableProperty]
    private bool isActive;

    private static readonly CultureInfo SpanishCulture = new("es-ES");
}

/// <summary>Validación del formulario «Editar persona» (tarea-57-ficha-persona.md §4.2).</summary>
public sealed record PersonEditValidation(string? NameError, string? BirthError, string? DeathError)
{
    /// <summary>No hay ningún error.</summary>
    public bool IsValid => NameError is null && BirthError is null && DeathError is null;

    /// <summary>Formulario válido.</summary>
    public static PersonEditValidation Ok { get; } = new(null, null, null);
}

/// <summary>
/// Ficha de una persona montada sobre <see cref="PhotoWorkspaceViewModel"/>: identidad, nota, años,
/// «aparece con» y sus fotos con la rejilla y la vista previa comunes
/// (docs/diseno-grafico/tarea-57-ficha-persona.md).
/// </summary>
public partial class PersonDetailViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Anchos de la columna de la ficha (tarea-57-ficha-persona.md §9).</summary>
    public const double MinPaneWidth = 264;
    public const double MaxPaneWidth = 480;
    public const double DefaultPaneWidth = 320;

    /// <summary>Caras que se muestran de golpe en «Cambiar retrato» antes de «Ver más» (§4.3.1).</summary>
    private const int FaceChoicePage = 48;

    /// <summary>
    /// Caras de una misma carpeta que caben en la primera página del selector. Deja sitio a otras
    /// épocas; si no hay variedad suficiente, la página se completa igualmente.
    /// </summary>
    private const int MaxFacesPerFolderOnFirstPage = 3;

    /// <summary>Confirmadas por debajo de las cuales se ofrecen también las caras sugeridas.</summary>
    public const int MinimumConfirmedFaces = 12;

    /// <summary>Puntuación mínima de una sugerencia para ofrecerla como retrato provisional.</summary>
    public const double SuggestedMinimumScore = 0.60;

    /// <summary>Años seguidos sin fotos a partir de los cuales se pliegan en un hueco (§3.3).</summary>
    private const int CollapseRun = 3;

    private const string PaneWidthKey = "people.detailWidth";
    private const string SortKey = "people.detailSort";

    private readonly AppServices _services;
    private readonly long _personId;
    private readonly SemaphoreSlim _periodGate = new(1, 1);
    private long? _coverFaceId;
    private CoverCrop? _coverCrop;
    private long? _portraitFaceId;
    private CoverCrop? _portraitCrop;
    private Task _pendingPortrait = Task.CompletedTask;
    private Dictionary<long, PersonCover> _coverByPerson = new();
    private bool _missingNotified;
    private bool _suppressFilterReload;
    private List<CoverCandidate> _candidates = new();
    private List<FaceChoice> _allFaceChoices = new();
    private int _visibleFaceCount;
    private CancellationTokenSource? _faceCropCts;
    private Task _pendingPeriod = Task.CompletedTask;
    private IReadOnlyDictionary<int, int> _personYears = new Dictionary<int, int>();
    private int _personUndated;
    private int _allPhotoCount;
    private bool _disposed;
    private bool _photosDirty;
    private readonly PhotosChangedCoalescer _photosCoalescer = new();
    private Task _pendingPhotos = Task.CompletedTask;

    /// <summary>La ficha está visible; oculta, solo marca los avisos como pendientes.</summary>
    internal bool IsActive { get; private set; } = System.Windows.Application.Current is null;

    /// <summary>Crea la ficha de una persona de una colección abierta.</summary>
    public PersonDetailViewModel(AppServices services, long personId)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _personId = personId;
        Person = new Person(personId, string.Empty, null, null, null, null, null);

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
        Workspace.SelectionChanged += (_, _) => OnSelectionChanged();
        Workspace.ViewerRequested += (_, _) => ViewerRequested?.Invoke(this, EventArgs.Empty);
        Workspace.Grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PhotoGridViewModel.Cells) or nameof(PhotoGridViewModel.ResultText))
                OnPropertyChanged(nameof(HeaderSubtitle));
        };
        Filter.FilterChanged += (_, _) => OnFilterChanged();

        Grid.Sort = LoadSort();
        PaneWidth = LoadPaneWidth();
        _services.PhotosChanged += OnPhotosChanged;

        // Con ventana, la vista carga en segundo plano (ReloadAsync); sin ella (pruebas) se lee aquí.
        if (System.Windows.Application.Current is null)
            Reload();
    }

    /// <summary>Espera a la recarga por <see cref="AppServices.PhotosChanged"/>; lo usan las pruebas.</summary>
    internal Task WaitForPhotosRefreshAsync() => _pendingPhotos;

    /// <summary>Espera a la carga del retrato en curso; lo usan las pruebas.</summary>
    internal Task WaitForPortraitAsync() => _pendingPortrait;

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

    /// <summary>Datos de la persona. Si ya no existe, conserva el último valor conocido.</summary>
    public Person Person { get; private set; }

    /// <summary>Recorte redondo de su cara de portada, o null.</summary>
    public BitmapSource? Portrait { get; private set; }

    /// <summary>Iniciales de la cabecera cuando todavía no hay retrato (§3.1).</summary>
    public string Initials => PersonCard.BuildInitials(Person.Name);

    /// <summary>Años en que aparece, ascendente (sin filtros).</summary>
    public IReadOnlyList<YearBucket> Years { get; private set; } = Array.Empty<YearBucket>();

    /// <summary>Filas de la columna de años, con «Todos los años» delante y «Sin fecha» al final.</summary>
    public IReadOnlyList<TimelineRow> Rows { get; private set; } = Array.Empty<TimelineRow>();

    /// <summary>Personas con las que aparece, por fotos compartidas.</summary>
    public IReadOnlyList<CoPersonCard> AppearsWith { get; private set; } = Array.Empty<CoPersonCard>();

    /// <summary>Hay personas en «Aparece con».</summary>
    public bool HasAppearsWith => AppearsWith.Count > 0;

    /// <summary>Fotos de la persona en el periodo elegido, en el orden de la rejilla.</summary>
    public IReadOnlyList<long> PhotoIds { get; private set; } = Array.Empty<long>();

    /// <summary>La persona existe todavía.</summary>
    public bool Exists { get; private set; }

    /// <summary>Se puede editar (Modo organizar y colección con escritura).</summary>
    public bool CanEdit => _services.Settings.OrganizeMode && !(_services.Session?.ReadOnly ?? true);

    /// <summary>Tiene caras confirmadas: se puede abrir la mesa de caras filtrada.</summary>
    public bool CanReviewFaces => FaceCount > 0;

    /// <summary>Hay otra persona a la que fundir esta.</summary>
    public bool CanMerge => MergeTargets.Count > 0;

    /// <summary>Caras confirmadas de la persona.</summary>
    public int FaceCount { get; private set; }

    /// <summary>Mensaje que acompaña a la vuelta a la lista cuando la persona ya no existe.</summary>
    public string MissingMessage => "Esa persona ya no existe.";

    /// <summary>Años de vida «1931 – 2019» o null.</summary>
    public string? LifeYears => (Person.BirthYear, Person.DeathYear) switch
    {
        (int birth, int death) => $"{birth} – {death}",
        (int birth, null) => $"desde {birth}",
        (null, int death) => $"hasta {death}",
        _ => null,
    };

    /// <summary>Línea de la cabecera: años de vida y relación («1931 – 2019 · padre»).</summary>
    public string HeaderMeta => string.Join(" · ",
        new[] { LifeYears, Person.Relation }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>Nota de la persona, o null.</summary>
    public string? Note => Person.Note;

    /// <summary>La nota no cabe en las tres líneas del bloque fijo.</summary>
    public bool HasLongNote => Note is { Length: > 150 } || (Note?.Contains('\n') ?? false);

    /// <summary>La nota está desplegada.</summary>
    [ObservableProperty]
    private bool isNoteExpanded;

    /// <summary>Alto máximo del texto de la nota (60 con tres líneas, sin tope al desplegarla).</summary>
    public double NoteMaxHeight => IsNoteExpanded ? double.PositiveInfinity : 60;

    partial void OnIsNoteExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(NoteMaxHeight));
        OnPropertyChanged(nameof(NoteToggleText));
    }

    /// <summary>Texto del enlace de la nota.</summary>
    public string NoteToggleText => IsNoteExpanded ? "Leer menos" : "Leer más";

    /// <summary>Comando: despliega o pliega la nota.</summary>
    [RelayCommand]
    private void ToggleNote() => IsNoteExpanded = !IsNoteExpanded;

    /// <summary>«1.234 fotos · de 1958 a 2019», que describe a la persona y no la vista.</summary>
    public string PhotosAndPeriodText
    {
        get
        {
            string photos = PhotosText(_allPhotoCount);
            YearBucket[] dated = Years.Where(bucket => bucket.Count > 0).ToArray();
            if (dated.Length == 0)
                return photos;

            int first = dated[0].Year;
            int last = dated[^1].Year;
            return first == last ? $"{photos} · en {first}" : $"{photos} · de {first} a {last}";
        }
    }

    /// <summary>«1.234 fotos» de la persona, sin filtros.</summary>
    public string PhotosCountText => PhotosText(_allPhotoCount);

    /// <summary>Periodo elegido: «Todos los años», «1968», «Años 60» o «Sin fecha».</summary>
    public string YearFilterText =>
        AllYearsSelected ? "Todos los años"
        : UndatedSelected ? "Sin fecha"
        : SelectedYear is int year ? year.ToString(CultureInfo.InvariantCulture)
        : SelectedDecade is int decade ? DecadeLabel.DecadeLabelText(decade)
        : "Todos los años";

    /// <summary>Hay fotos que mostrar en el periodo y con los chips actuales.</summary>
    public bool HasPhotos => Grid.Cells.Count > 0;

    /// <summary>La persona tiene alguna foto, con o sin fecha.</summary>
    public bool HasAnyPhotos => _allPhotoCount > 0;

    /// <summary>Hay fotos sin fecha pero ninguna fechada (§6).</summary>
    public bool ShowNoDatesMessage => Years.Count == 0 && _personUndated > 0;

    /// <summary>Título del estado vacío de las fotos (docs/DISENO.md §13).</summary>
    public string PhotosEmptyTitle => HasAnyPhotos ? "Ninguna foto cumple estos filtros" : "Todavía no hay fotos de esta persona";

    /// <summary>Texto del estado vacío de las fotos.</summary>
    public string PhotosEmptyMessage => HasAnyPhotos
        ? "Prueba a quitar alguno de los filtros."
        : "Cuando confirmes sus caras en las fotos, aparecerán aquí.";

    /// <summary>Título de la cabecera de la rejilla: el nombre de la persona.</summary>
    public string HeaderTitle => Person.Name;

    /// <summary>
    /// Recuento de la cabecera de la rejilla (tarea-57-ficha-persona.md §5): «1.234 fotos»,
    /// «46 fotos en 1968», «412 fotos en los años 60», «57 fotos sin fecha», con «12 de …» si hay chips.
    /// </summary>
    public string HeaderSubtitle
    {
        get
        {
            int total = PeriodTotal();
            int shown = Grid.Cells.Count;
            bool chips = !Filter.Filter.IsEmpty;

            if (AllYearsSelected)
                return chips ? $"{shown.ToString("N0", Spanish)} de {PhotosText(total)}" : PhotosText(total);

            if (UndatedSelected)
                return chips ? $"{shown.ToString("N0", Spanish)} de {PhotosText(total)} sin fecha" : $"{PhotosText(total)} sin fecha";

            string period = SelectedYear is int year
                ? $"en {year}"
                : SelectedDecade is int decade ? $"en los años {decade % 100:00}" : string.Empty;

            return chips
                ? $"{shown.ToString("N0", Spanish)} de {PhotosText(total)} {period}"
                : $"{PhotosText(total)} {period}";
        }
    }

    /// <summary>La vista abre el visor con la selección de la rejilla (tarea 58).</summary>
    public event EventHandler? ViewerRequested;

    /// <summary>La ficha se cierra: la persona ya no existe.</summary>
    public event EventHandler? Missing;

    /// <summary>La persona se ha fundido en otra: la ficha pasa a la que se queda.</summary>
    public event EventHandler<long>? Merged;

    /// <summary>La vista abre la mesa de caras filtrada a esta persona.</summary>
    public event EventHandler<long>? ReviewFacesRequested;

    /// <summary>La ficha navega (periodo o chips): el historial apila un paso.</summary>
    public event EventHandler? NavigationChanged;

    // ------------------------------------------------------------------ Selección de periodo

    /// <summary>Están elegidas todas las fotos de la persona (sin filtro de periodo).</summary>
    [ObservableProperty]
    private bool allYearsSelected = true;

    /// <summary>Año por el que se filtran las fotos de la ficha, o null.</summary>
    [ObservableProperty]
    private int? selectedYear;

    /// <summary>Década por la que se filtran las fotos de la ficha, o null.</summary>
    [ObservableProperty]
    private int? selectedDecade;

    /// <summary>Están elegidas las fotos sin fecha.</summary>
    [ObservableProperty]
    private bool undatedSelected;

    partial void OnSelectedYearChanged(int? value)
    {
        OnPropertyChanged(nameof(YearFilterText));
        OnPropertyChanged(nameof(PhotosEmptyTitle));
        OnPropertyChanged(nameof(PhotosEmptyMessage));
    }

    partial void OnSelectedDecadeChanged(int? value) => OnPropertyChanged(nameof(YearFilterText));

    partial void OnUndatedSelectedChanged(bool value) => OnPropertyChanged(nameof(YearFilterText));

    partial void OnAllYearsSelectedChanged(bool value) => OnPropertyChanged(nameof(YearFilterText));

    /// <summary>Elige todos los años (quita el filtro de periodo).</summary>
    public Task SelectAllYearsAsync() => SetPeriodAsync(null, null, false);

    /// <summary>Elige un año; si ya estaba elegido, no hace nada (§3.3).</summary>
    public async Task SelectYearAsync(int year)
    {
        if (!AllYearsSelected && SelectedYear == year)
            return;

        await SetPeriodAsync(year, null, false).ConfigureAwait(true);
    }

    /// <summary>Elige una década entera por su año inicial.</summary>
    public Task SelectDecadeAsync(int decade) => SetPeriodAsync(null, decade, false);

    /// <summary>Elige las fotos sin fecha.</summary>
    public Task SelectUndatedAsync() => SetPeriodAsync(null, null, true);

    /// <summary>Quita el periodo (Esc y «Todos los años»).</summary>
    public Task ClearSelectionAsync() => SetPeriodAsync(null, null, false);

    /// <summary>Comando: elige la fila indicada (año, década, «Todos los años» o «Sin fecha»).</summary>
    [RelayCommand]
    private Task SelectRowAsync(TimelineRow? row) => row switch
    {
        { Kind: TimelineRowKind.Decade, Decade: null } => SelectAllYearsAsync(),
        { Kind: TimelineRowKind.Decade, Decade: int decade } => SelectDecadeAsync(decade),
        { Kind: TimelineRowKind.Year, Year: int year } => SelectYearAsync(year),
        { Kind: TimelineRowKind.Undated } => SelectUndatedAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>Comando: quita el periodo elegido (Esc).</summary>
    [RelayCommand]
    private Task ClearSelection() => ClearSelectionAsync();

    private async Task SetPeriodAsync(int? year, int? decade, bool undated)
    {
        bool all = year is null && decade is null && !undated;
        if (AllYearsSelected == all && SelectedYear == year && SelectedDecade == decade && UndatedSelected == undated)
            return;

        _suppressFilterReload = true;
        try
        {
            AllYearsSelected = all;
            SelectedYear = year;
            SelectedDecade = decade;
            UndatedSelected = undated;
        }
        finally
        {
            _suppressFilterReload = false;
        }

        RefreshSelectionMarks();
        OnPropertyChanged(nameof(HeaderTitle));
        NavigationChanged?.Invoke(this, EventArgs.Empty);
        _pendingPeriod = ReloadPeriodAsync(null);
        await _pendingPeriod.ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ Teclado de la lista de años

    /// <summary>↓: avanza al siguiente año con fotos o a «Sin fecha».</summary>
    public Task MoveToNextAsync() => MoveYearAsync(1);

    /// <summary>↑: retrocede al año anterior con fotos, o a «Todos los años».</summary>
    public Task MoveToPreviousAsync() => MoveYearAsync(-1);

    private Task MoveYearAsync(int direction)
    {
        List<int> years = Years.Where(bucket => bucket.Count > 0).Select(bucket => bucket.Year).ToList();
        if (years.Count == 0)
            return Task.CompletedTask;

        if (AllYearsSelected)
            return direction > 0 ? SelectYearAsync(years[0]) : Task.CompletedTask;

        if (UndatedSelected)
            return direction < 0 ? SelectYearAsync(years[^1]) : Task.CompletedTask;

        if (SelectedYear is int current)
        {
            int index = years.IndexOf(current);
            if (direction > 0)
            {
                if (index >= 0 && index < years.Count - 1)
                    return SelectYearAsync(years[index + 1]);
                return _personUndated > 0 ? SelectUndatedAsync() : Task.CompletedTask;
            }

            return index > 0 ? SelectYearAsync(years[index - 1]) : SelectAllYearsAsync();
        }

        if (SelectedDecade is int decade)
            return SelectDecadeAsync(direction > 0
                ? Math.Min(decade + 10, years[^1] / 10 * 10)
                : Math.Max(decade - 10, years[0] / 10 * 10));

        return SelectAllYearsAsync();
    }

    /// <summary>←: desde un año, sube a la cabecera de su década y la elige.</summary>
    public Task MoveToDecadeAsync() => SelectedYear is int year
        ? SelectDecadeAsync(year / 10 * 10)
        : Task.CompletedTask;

    /// <summary>→: desde una cabecera de década, entra en su primer año con fotos.</summary>
    public Task MoveIntoDecadeAsync()
    {
        if (SelectedDecade is not int decade)
            return Task.CompletedTask;

        int first = Years.Where(bucket => bucket.Count > 0 && bucket.Year / 10 * 10 == decade)
            .Select(bucket => bucket.Year).DefaultIfEmpty(-1).First();
        return first >= 0 ? SelectYearAsync(first) : Task.CompletedTask;
    }

    /// <summary>Inicio: «Todos los años».</summary>
    public Task MoveToFirstAsync() => SelectAllYearsAsync();

    /// <summary>Fin: «Sin fecha» si la hay; si no, el último año con fotos.</summary>
    public Task MoveToLastAsync()
    {
        if (_personUndated > 0)
            return SelectUndatedAsync();

        int last = Years.Where(bucket => bucket.Count > 0)
            .Select(bucket => bucket.Year).DefaultIfEmpty(-1).Last();
        return last >= 0 ? SelectYearAsync(last) : Task.CompletedTask;
    }

    /// <summary>Re Pág: década anterior.</summary>
    public Task MoveToPreviousDecadeAsync()
    {
        List<int> decades = Years.Where(bucket => bucket.Count > 0)
            .Select(bucket => bucket.Year / 10 * 10).Distinct().OrderBy(decade => decade).ToList();
        if (decades.Count == 0)
            return Task.CompletedTask;

        int current = SelectedDecade ?? (SelectedYear is int year ? year / 10 * 10 : decades[^1]);
        int target = decades.LastOrDefault(decade => decade < current, decades[0]);
        return SelectDecadeAsync(target);
    }

    /// <summary>Av Pág: década siguiente.</summary>
    public Task MoveToNextDecadeAsync()
    {
        List<int> decades = Years.Where(bucket => bucket.Count > 0)
            .Select(bucket => bucket.Year / 10 * 10).Distinct().OrderBy(decade => decade).ToList();
        if (decades.Count == 0)
            return Task.CompletedTask;

        int current = SelectedDecade ?? (SelectedYear is int year ? year / 10 * 10 : decades[0]);
        int target = decades.FirstOrDefault(decade => decade > current, decades[^1]);
        return SelectDecadeAsync(target);
    }

    // ------------------------------------------------------------------ Aparece con

    /// <summary>Comando: pone o quita el chip de esa persona en la barra de filtros.</summary>
    [RelayCommand]
    private Task ToggleCoPersonAsync(CoPersonCard? card) =>
        card is null ? Task.CompletedTask : ToggleCoPersonAsync(card.PersonId);

    /// <summary>Pone o quita el chip de una persona de «aparece con».</summary>
    public async Task ToggleCoPersonAsync(long personId)
    {
        bool active = Filter.Filter.PersonIds.Contains(personId);
        if (active)
            Filter.RemoveChip($"person:{personId}");
        else
            Filter.AddPerson(personId);

        await WaitForPeriodAsync().ConfigureAwait(true);
        RefreshCoPersonMarks();
    }

    /// <summary>Espera a que termine la recarga del periodo en curso; lo usan las pruebas.</summary>
    internal Task WaitForPeriodAsync() => _pendingPeriod;

    /// <summary>Foto de un paso del historial restaurado antes de que la ficha cargara.</summary>
    private long? _restorePhotoId;

    private void OnFilterChanged()
    {
        if (_suppressFilterReload)
            return;

        _pendingPeriod = ReloadPeriodAsync(null);
        BackgroundTask.Run(_pendingPeriod, _services,
            "No puedo aplicar el filtro", "No se ha podido filtrar la ficha de la persona");
        RefreshCoPersonMarks();
    }

    /// <summary>Marca las filas de «aparece con» según los chips activos.</summary>
    private void RefreshCoPersonMarks()
    {
        IReadOnlyList<long> people = Filter.Filter.PersonIds;
        foreach (CoPersonCard card in AppearsWith)
            card.IsActive = people.Contains(card.PersonId);
    }

    // ------------------------------------------------------------------ Edición

    /// <summary>Nombre en edición.</summary>
    [ObservableProperty]
    private string editName = string.Empty;

    /// <summary>Año de nacimiento en edición.</summary>
    [ObservableProperty]
    private string editBirthYear = string.Empty;

    /// <summary>Año de fallecimiento en edición.</summary>
    [ObservableProperty]
    private string editDeathYear = string.Empty;

    /// <summary>Relación en edición («padre», «tía»).</summary>
    [ObservableProperty]
    private string editRelation = string.Empty;

    /// <summary>Nota en edición.</summary>
    [ObservableProperty]
    private string editNote = string.Empty;

    partial void OnEditNameChanged(string value)
    {
        NameError = null;
        SaveError = null;
    }

    partial void OnEditBirthYearChanged(string value)
    {
        BirthError = null;
        DeathError = null;
        SaveError = null;
    }

    partial void OnEditDeathYearChanged(string value)
    {
        DeathError = null;
        SaveError = null;
    }

    /// <summary>Error del campo Nombre.</summary>
    [ObservableProperty]
    private string? nameError;

    /// <summary>Error del campo Nacimiento.</summary>
    [ObservableProperty]
    private string? birthError;

    /// <summary>Error del campo Fallecimiento.</summary>
    [ObservableProperty]
    private string? deathError;

    /// <summary>Error al escribir en la base.</summary>
    [ObservableProperty]
    private string? saveError;

    /// <summary>Hay errores que enseñar.</summary>
    public bool HasEditErrors => NameError is not null || BirthError is not null || DeathError is not null;

    /// <summary>Hay un error de base de datos que enseñar.</summary>
    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    partial void OnNameErrorChanged(string? value) => OnPropertyChanged(nameof(HasEditErrors));

    partial void OnBirthErrorChanged(string? value) => OnPropertyChanged(nameof(HasEditErrors));

    partial void OnDeathErrorChanged(string? value) => OnPropertyChanged(nameof(HasEditErrors));

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    /// <summary>Formulario de edición abierto (la vista muestra la ventana modal).</summary>
    [ObservableProperty]
    private bool isEditing;

    /// <summary>Comando: abre el formulario de edición con los datos actuales.</summary>
    [RelayCommand]
    private void EditDetails()
    {
        if (!CanEdit || !Exists)
            return;

        EditName = Person.Name;
        EditBirthYear = Person.BirthYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        EditDeathYear = Person.DeathYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        EditRelation = Person.Relation ?? string.Empty;
        EditNote = Person.Note ?? string.Empty;
        NameError = null;
        BirthError = null;
        DeathError = null;
        SaveError = null;
        IsEditing = true;
    }

    /// <summary>Cierra el formulario sin guardar (Cancelar o Esc).</summary>
    public void CancelEdit() => IsEditing = false;

    /// <summary>Valida los campos con los mensajes literales del diseño (§4.2).</summary>
    public PersonEditValidation ValidateEdit()
    {
        int currentYear = DateTime.Now.Year;
        string name = EditName.Trim();
        string? nameError = name.Length == 0 ? "Escribe un nombre." : null;

        int? birth = ParseYear(EditBirthYear);
        string? birthError = ValidateYear(EditBirthYear, birth, currentYear);
        int? death = ParseYear(EditDeathYear);
        string? deathError = ValidateYear(EditDeathYear, death, currentYear);
        if (deathError is null && birth is int born && death is int died && died < born)
            deathError = "No puede ser anterior al año de nacimiento.";

        NameError = nameError;
        BirthError = birthError;
        DeathError = deathError;
        return new PersonEditValidation(nameError, birthError, deathError);
    }

    private static string? ValidateYear(string text, int? year, int maxYear)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
            return null;
        return trimmed.Length == 4 && year is int value && value is >= 1800 && value <= maxYear
            ? null
            : "Escribe el año con cuatro cifras, por ejemplo 1931.";
    }

    /// <summary>Guarda los datos editados; true si se escribió en la base.</summary>
    public async Task<bool> SaveDetailsAsync()
    {
        if (!CanEdit || !Exists || _services.Session is null)
            return false;

        if (!ValidateEdit().IsValid)
            return false;

        string name = EditName.Trim();
        Person updated = Person with
        {
            Name = name,
            BirthYear = ParseYear(EditBirthYear),
            DeathYear = ParseYear(EditDeathYear),
            Relation = string.IsNullOrWhiteSpace(EditRelation) ? null : EditRelation.Trim(),
            Note = string.IsNullOrWhiteSpace(EditNote) ? null : EditNote,
        };

        bool written;
        try
        {
            written = await RunDatabaseAsync(session => session.Db.Catalog.UpdatePerson(updated)).ConfigureAwait(true);
        }
        catch (DuplicateNameException)
        {
            Person? clash = await RunDatabaseAsync(session => session.Db.Catalog.FindPersonByName(name)).ConfigureAwait(true);
            if (clash is null)
                return false;

            bool merge = _services.Dialogs.Confirm("Ese nombre ya existe",
                $"Ya existe “{clash.Name}”. ¿Unir las dos personas?", "Unir");
            if (!merge)
                return false;

            IsEditing = false;
            BeginMerge(clash.Id);
            return false;
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("guardar los cambios");
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SaveError = "No se han podido guardar los datos. Vuelve a intentarlo; no se ha cambiado nada.";
            Trace.TraceWarning($"No puedo guardar los datos de la persona {_personId}: {ex.Message}");
            return false;
        }

        if (!written)
            return false;

        IsEditing = false;
        _services.RaiseFacesChanged();
        await ReloadAsync().ConfigureAwait(true);
        return true;
    }

    // ------------------------------------------------------------------ Retrato

    /// <summary>Cara de portada elegida.</summary>
    [ObservableProperty]
    private long? selectedCoverFaceId;

    /// <summary>Cara de portada elegida.</summary>
    public bool HasPortrait => Portrait is not null;

    /// <summary>Selector de portada abierto (la vista muestra la ventana modal).</summary>
    [ObservableProperty]
    private bool isChoosingCover;

    partial void OnIsChoosingCoverChanged(bool value)
    {
        if (value)
        {
            LoadFaceCrops();
        }
        else
        {
            CancelFaceCropLoads();
        }
    }

    /// <summary>Comando: abre el selector de retrato.</summary>
    [RelayCommand]
    private void ChooseCover()
    {
        if (!CanEdit || !Exists)
            return;

        CoverError = null;
        IsChoosingCover = true;
    }

    /// <summary>Cierra el selector de retrato sin cambiar nada.</summary>
    public void CloseCoverChooser() => IsChoosingCover = false;

    /// <summary>Se está aplicando el retrato elegido.</summary>
    [ObservableProperty]
    private bool isApplyingCover;

    /// <summary>Motivo del último fallo al cambiar el retrato, o null.</summary>
    [ObservableProperty]
    private string? coverError;

    partial void OnIsApplyingCoverChanged(bool value) => OnPropertyChanged(nameof(CanChooseCover));

    partial void OnCoverErrorChanged(string? value) => OnPropertyChanged(nameof(HasCoverError));

    /// <summary>No hay una aplicación de retrato en curso: se pueden elegir caras.</summary>
    public bool CanChooseCover => !IsApplyingCover;

    /// <summary>Hay un fallo al cambiar el retrato que mostrar dentro del selector.</summary>
    public bool HasCoverError => !string.IsNullOrEmpty(CoverError);

    /// <summary>Orden de las candidatas del selector: por calidad (mejor retrato) o por fecha.</summary>
    [ObservableProperty]
    private FaceOrder orderMode = FaceOrder.Quality;

    partial void OnOrderModeChanged(FaceOrder value)
    {
        OnPropertyChanged(nameof(IsQualityOrder));
        OnPropertyChanged(nameof(IsDateOrder));
        if (_candidates.Count > 0)
            RebuildFaceChoices(value);
    }

    /// <summary>El selector ordena por calidad (por defecto). Enlazable con dos direcciones.</summary>
    public bool IsQualityOrder
    {
        get => OrderMode == FaceOrder.Quality;
        set
        {
            if (value)
                OrderMode = FaceOrder.Quality;
        }
    }

    /// <summary>El selector ordena por fecha. Enlazable con dos direcciones.</summary>
    public bool IsDateOrder
    {
        get => OrderMode == FaceOrder.Date;
        set
        {
            if (value)
                OrderMode = FaceOrder.Date;
        }
    }

    /// <summary>Caras con recorte que se muestran en la tanda actual del selector de retrato.</summary>
    public IReadOnlyList<FaceChoice> FaceChoices { get; private set; } = Array.Empty<FaceChoice>();

    /// <summary>Hay caras con recorte que ofrecer como retrato.</summary>
    public bool HasFaceChoices => _allFaceChoices.Count > 0;

    /// <summary>Quedan caras con recorte por mostrar tras la tanda actual.</summary>
    public bool HasMoreFaces => _visibleFaceCount < _allFaceChoices.Count;

    /// <summary>Texto del botón de la siguiente tanda, o null si ya se ven todas.</summary>
    public string? ShowMoreText { get; private set; }

    /// <summary>Título del selector: «Elige el retrato de Carlos».</summary>
    public string CoverChooserTitle => $"Elige el retrato de {Person.Name}";

    /// <summary>Subtítulo del selector: «Haz clic en la cara que mejor lo represente · 214 caras».</summary>
    public string CoverChooserSubtitle =>
        $"Haz clic en la cara que mejor lo represente · {CountText(_allFaceChoices.Count)}";

    /// <summary>Mensaje cuando la persona aún no tiene ninguna cara candidata.</summary>
    public string NoFaceChoicesMessage =>
        $"Todavía no hay caras de {Person.Name}. " +
        "Confírmalas en la mesa de caras y aparecerán aquí.";

    /// <summary>Comando: muestra la siguiente tanda de 48 caras en el selector de retrato.</summary>
    [RelayCommand]
    private void ShowMoreFaces()
    {
        if (!HasMoreFaces)
            return;

        _visibleFaceCount = Math.Min(_visibleFaceCount + FaceChoicePage, _allFaceChoices.Count);
        PublishFaceChoices();
        LoadFaceCrops();
    }

    /// <summary>Elige la cara de portada de la persona y, tras elegir, su encuadre.</summary>
    [RelayCommand]
    private async Task SetCoverAsync(long faceId)
    {
        if (!CanEdit || !Exists || _services.Session is null)
            return;

        CoverError = null;
        FaceFrame? frame = await RunDatabaseAsync(session => ReadFaceFrame(session, faceId)).ConfigureAwait(true);
        if (frame is null)
        {
            CoverError = "No se encuentra la foto de esa cara. Vuelve a intentarlo; no se ha cambiado nada.";
            return;
        }

        CoverCrop? initial = faceId == _coverFaceId && _coverCrop is { IsValid: true } saved
            ? saved
            : PortraitCrop.FromFace(frame.Rect, frame.PhotoWidth, frame.PhotoHeight, HomeCover.PortraitAspect());

        CoverCrop? crop;
        try
        {
            crop = _services.Dialogs.CropCover(frame.Path, HomeCover.PortraitAspect(), initial,
                "Encuadrar el retrato",
                "Arrastra la foto y usa la rueda o la barra para elegir qué parte se verá en la ficha.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedImageException)
        {
            CoverError = "No se puede leer esa foto. " + ex.Message;
            return;
        }

        if (crop is not { IsValid: true } chosen)
            return;

        IsApplyingCover = true;
        bool suggested = _candidates.Any(candidate => candidate.FaceId == faceId && candidate.IsUnconfirmed);
        bool written;
        try
        {
            written = await RunDatabaseAsync(session =>
            {
                if (!suggested)
                {
                    session.Db.Catalog.SetPersonCover(_personId, faceId, chosen);
                    return true;
                }

                using (session.Db.Undo.BeginGroup("Confirmar el retrato sugerido"))
                {
                    session.Db.Catalog.AssignFaces(new[] { faceId }, _personId);
                    session.Db.Catalog.SetPersonCover(_personId, faceId, chosen);
                }

                return true;
            }).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            IsApplyingCover = false;
            ReportReadOnly("cambiar el retrato");
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            IsApplyingCover = false;
            CoverError = "No se ha podido cambiar el retrato. Vuelve a intentarlo; " +
                "tus fotos y datos no se han tocado.";
            Trace.TraceWarning($"No puedo cambiar el retrato de la persona {_personId}: {ex.Message}");
            return;
        }

        IsApplyingCover = false;
        if (!written)
            return;

        IsChoosingCover = false;
        SelectedCoverFaceId = faceId;
        _services.RaiseFacesChanged();
        await ReloadAsync().ConfigureAwait(true);
        _services.Dialogs.Toast($"Retrato de {Person.Name} cambiado", "Deshacer", UndoLast);
    }

    /// <summary>Rectángulo de la cara y datos de su foto, para el encuadre inicial.</summary>
    private static FaceFrame? ReadFaceFrame(CollectionSession session, long faceId)
    {
        Face? face = session.Db.Catalog.GetFace(faceId);
        Photo? photo = face is null ? null : session.Db.Catalog.GetPhoto(face.PhotoId);
        if (face is null || photo is null)
            return null;

        return new FaceFrame(face.Rect, photo.Width, photo.Height,
            RelPath.ToAbsolute(session.RootPath, photo.RelPath));
    }

    private sealed record FaceFrame(NormRect Rect, int PhotoWidth, int PhotoHeight, string Path);

    // ------------------------------------------------------------------ Fundir y borrar

    /// <summary>Otras personas, candidatas a fundir con esta.</summary>
    public IReadOnlyList<Person> MergeTargets { get; private set; } = Array.Empty<Person>();

    /// <summary>Búsqueda de la ventana «Fundir» (por cualquier parte del nombre, sin tildes).</summary>
    [ObservableProperty]
    private string mergeQuery = string.Empty;

    partial void OnMergeQueryChanged(string value) => PublishMergeTargets();

    /// <summary>Personas que casan con la búsqueda de la ventana «Fundir».</summary>
    public IReadOnlyList<Person> MergeTargetsFiltered { get; private set; } = Array.Empty<Person>();

    /// <summary>Persona elegida en la ventana «Fundir».</summary>
    [ObservableProperty]
    private Person? mergeTarget;

    partial void OnMergeTargetChanged(Person? value) => OnPropertyChanged(nameof(HasMergeTarget));

    /// <summary>Hay una persona elegida para fundir.</summary>
    public bool HasMergeTarget => MergeTarget is not null;

    /// <summary>Error al fundir, o null.</summary>
    [ObservableProperty]
    private string? mergeError;

    partial void OnMergeErrorChanged(string? value) => OnPropertyChanged(nameof(HasMergeError));

    /// <summary>Hay un error de fusión que enseñar.</summary>
    public bool HasMergeError => !string.IsNullOrEmpty(MergeError);

    /// <summary>Hay resultados en la búsqueda de la ventana «Fundir».</summary>
    public bool HasMergeMatches => MergeTargetsFiltered.Count > 0;

    /// <summary>Selector de persona para fundir abierto (la vista muestra la ventana modal).</summary>
    [ObservableProperty]
    private bool isMerging;

    /// <summary>Comando: abre la ventana «Fundir».</summary>
    [RelayCommand]
    private void MergeInto()
    {
        if (!CanEdit || !Exists || !CanMerge)
            return;

        BeginMerge(null);
    }
    /// <summary>Prepara la ventana «Fundir», opcionalmente con una persona ya elegida.</summary>
    public void BeginMerge(long? targetId)
    {
        MergeQuery = string.Empty;
        MergeError = null;
        PublishMergeTargets();
        MergeTarget = targetId is long id ? MergeTargets.FirstOrDefault(person => person.Id == id) : null;
        IsMerging = true;
    }

    /// <summary>Cierra la ventana «Fundir» sin cambios.</summary>
    public void CloseMerge() => IsMerging = false;

    /// <summary>Comando: funde esta persona en la elegida; deshacible.</summary>
    [RelayCommand]
    private async Task MergeWithAsync(long targetId)
    {
        if (!CanEdit || !Exists || targetId == _personId)
            return;

        await MergeIntoAsync(_personId, targetId).ConfigureAwait(true);
    }

    /// <summary>Funde esta persona en otra; deshacible. La ficha pasa a la que se queda.</summary>
    public Task MergeWithPersonAsync(long targetId) =>
        CanEdit && Exists && targetId != _personId ? MergeIntoAsync(_personId, targetId) : Task.CompletedTask;

    /// <summary>Funde esta persona en otra; deshacible. La ficha pasa a la que se queda.</summary>
    public Task MergeWithAsync(Person? target) =>
        target is null ? Task.CompletedTask : MergeWithPersonAsync(target.Id);

    /// <summary>Comando: borra la persona tras confirmar; sus caras quedan sin nombre y es deshacible.</summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!CanEdit || !Exists || _services.Session is null)
            return;

        bool confirmed = _services.Dialogs.Confirm("Borrar persona",
            $"¿Borrar «{Person.Name}»? Sus caras quedarán sin nombre.", "Borrar", danger: true);
        if (!confirmed)
            return;

        bool written;
        try
        {
            written = await RunDatabaseAsync(session => session.Db.Catalog.DeletePerson(_personId)).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("borrar la persona");
            return;
        }

        if (!written)
            return;

        Exists = false;
        _missingNotified = true;
        OnPropertyChanged(nameof(Exists));
        _services.RaiseFacesChanged();
        _services.Dialogs.Toast($"«{Person.Name}» ya no está.", "Deshacer", UndoLast);
        Missing?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Comando: abre la mesa de caras filtrada a esta persona.</summary>
    [RelayCommand]
    private void ReviewFaces() => ReviewFacesRequested?.Invoke(this, _personId);

    private async Task MergeIntoAsync(long sourceId, long targetId)
    {
        bool written;
        try
        {
            written = await RunDatabaseAsync(session => session.Db.Catalog.MergePeople(sourceId, targetId)).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("fundir las personas");
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MergeError = "No se ha podido fundir. Vuelve a intentarlo; no se ha cambiado nada.";
            Trace.TraceWarning($"No puedo fundir la persona {sourceId} en {targetId}: {ex.Message}");
            return;
        }

        if (!written)
            return;

        string targetName = await RunDatabaseAsync(session =>
            session.Db.Catalog.GetPerson(targetId)?.Name ?? string.Empty).ConfigureAwait(true) ?? string.Empty;

        IsMerging = false;
        Exists = false;
        _missingNotified = true;
        OnPropertyChanged(nameof(Exists));
        _services.RaiseFacesChanged();
        _services.Dialogs.Toast($"{Person.Name} fundido con {targetName}", "Deshacer", UndoLast);
        Merged?.Invoke(this, targetId);
    }

    // ------------------------------------------------------------------ Ancho y estado

    /// <summary>Ancho de la columna de la ficha; se guarda al soltar el divisor (264–480).</summary>
    public double PaneWidth { get; private set; } = DefaultPaneWidth;

    /// <summary>Guarda el ancho de la columna al soltar el divisor.</summary>
    public void SavePaneWidth(double width)
    {
        PaneWidth = Math.Clamp(width, MinPaneWidth, MaxPaneWidth);
        _services.ViewState.SetDivider(PaneWidthKey, PaneWidth);
    }

    /// <summary>Vuelve al ancho normal (320) al hacer doble clic en el divisor.</summary>
    public void ResetPaneWidth()
    {
        PaneWidth = DefaultPaneWidth;
        _services.ViewState.SetDivider(PaneWidthKey, 0);
    }

    private double LoadPaneWidth() =>
        _services.ViewState.GetDivider(PaneWidthKey) is double width && width > 0
            ? Math.Clamp(width, MinPaneWidth, MaxPaneWidth)
            : DefaultPaneWidth;

    private PhotoSort LoadSort()
    {
        string? stored = _services.TryWithDatabase(session => session.Db.Catalog.GetSetting(SortKey));
        return Enum.TryParse(stored, out PhotoSort sort) ? sort : PhotoSort.DateAsc;
    }

    /// <summary>Guarda el orden de la rejilla (ajuste propio de la ficha).</summary>
    public void SaveSort(PhotoSort sort)
    {
        try
        {
            _services.TryWithDatabase(session => session.Db.Catalog.SetSetting(SortKey, sort.ToString()));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura no persiste.
        }
    }

    /// <summary>Captura el estado de la ficha dentro del paso de navegación de Personas.</summary>
    public NavigationState Capture(NavigationState state) => state with
    {
        AllYears = AllYearsSelected,
        Year = SelectedYear,
        Decade = SelectedDecade,
        Undated = UndatedSelected,
        PhotoId = Grid.Current?.PhotoId,
        Filter = Filter.Filter,
    };

    /// <summary>Restaura el periodo, los chips y la foto de un paso del historial.</summary>
    public void Restore(NavigationState state)
    {
        _suppressFilterReload = true;
        try
        {
            AllYearsSelected = state.AllYears || (state.Year is null && state.Decade is null && !state.Undated);
            SelectedYear = state.Year;
            SelectedDecade = state.Decade;
            UndatedSelected = state.Undated;
            if (state.Filter is { } filter)
                Filter.Apply(filter);
        }
        finally
        {
            _suppressFilterReload = false;
        }

        RefreshSelectionMarks();
        if (!Exists)
        {
            // La ficha aún no ha cargado (Atrás o Adelante recién creada): la carga inicial
            // (ReloadAsync) selecciona la foto.
            _restorePhotoId = state.PhotoId;
            return;
        }

        _pendingPeriod = ReloadPeriodAsync(state.PhotoId);
        BackgroundTask.Run(_pendingPeriod, _services,
            "No puedo mostrar el periodo", "No se han podido cargar las fotos de la ficha");
    }

    // ------------------------------------------------------------------ Carga

    /// <summary>Recalcula persona, años, «aparece con» y fotos (lo llama la vista).</summary>
    public void Reload() => ApplyMetadata(Read());

    /// <summary>Igual que <see cref="Reload"/> pero fuera del hilo de interfaz, con rejilla.</summary>
    public Task ReloadAsync() => BackgroundTask.GuardAsync(
        async () =>
        {
            Snapshot snapshot = await Task.Run(Read).ConfigureAwait(true);
            ApplyMetadata(snapshot);
            long? photoId = _restorePhotoId;
            _restorePhotoId = null;
            await ReloadPeriodAsync(photoId).ConfigureAwait(true);
        },
        _services, "No puedo mostrar la persona", "No he podido leer los datos de la persona");

    private Snapshot Read()
    {
        Snapshot? snapshot = _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            Person? person = catalog.GetPerson(_personId);
            if (person is null)
                return Snapshot.Missing;

            var stats = new PeopleStats(session.Db);
            IReadOnlyList<PersonSummary> all = stats.All();
            Dictionary<long, PersonCover> coverByPerson = all.ToDictionary(
                summary => summary.PersonId,
                summary => new PersonCover(summary.CoverFaceId,
                    summary.CoverFaceId is not null ? summary.CoverCrop : null));
            PersonCover own = coverByPerson.TryGetValue(_personId, out PersonCover? found)
                ? found
                : new PersonCover(person.CoverFaceId, null);
            long? coverFaceId = own.FaceId ?? person.CoverFaceId;
            IReadOnlyList<YearBucket> years = stats.YearsOf(_personId);
            var timeline = new CoreTimeline(session.Db);
            var bare = new PhotoFilter { PersonIds = new[] { _personId } };
            int undated = timeline.Undated(bare);

            return new Snapshot(
                person,
                years,
                stats.AppearsWith(_personId)
                    .Select(co => new CoPersonCard(co.PersonId, co.Name, co.SharedPhotos, null)).ToList(),
                QueryPhotos(session),
                ReadCoverCandidates(catalog),
                catalog.GetPeople().Where(other => other.Id != _personId).ToList(),
                coverFaceId,
                coverByPerson,
                own.Crop,
                catalog.GetFaces(new FaceQuery(PersonId: _personId, State: FaceState.Confirmed)).Count,
                years.Sum(bucket => bucket.Count) + undated);
        });

        return snapshot ?? Snapshot.Missing;
    }

    private void ApplyMetadata(Snapshot snapshot)
    {
        if (snapshot.Person is null)
        {
            Exists = false;
            OnPropertyChanged(nameof(Exists));
            NotifyMissing();
            return;
        }

        Person = snapshot.Person;
        Exists = true;
        Years = snapshot.Years;
        AppearsWith = snapshot.CoPersons;
        _coverByPerson = snapshot.CoverByPerson;
        _coverFaceId = snapshot.CoverFaceId;
        _coverCrop = snapshot.CoverCrop;
        SelectedCoverFaceId = _coverFaceId;
        _candidates = snapshot.FaceCandidates.ToList();
        MergeTargets = snapshot.MergeTargets;
        FaceCount = snapshot.FaceCount;
        _allPhotoCount = snapshot.AllPhotoCount;
        PhotoIds = snapshot.PhotoIds;
        _personYears = snapshot.Years.ToDictionary(bucket => bucket.Year, bucket => bucket.Count);
        _personUndated = snapshot.AllPhotoCount - snapshot.Years.Sum(bucket => bucket.Count);

        OnPropertyChanged(nameof(Exists));
        OnPropertyChanged(nameof(Person));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(LifeYears));
        OnPropertyChanged(nameof(HeaderMeta));
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasLongNote));
        OnPropertyChanged(nameof(PhotosAndPeriodText));
        OnPropertyChanged(nameof(PhotosCountText));
        OnPropertyChanged(nameof(YearFilterText));
        OnPropertyChanged(nameof(Years));
        OnPropertyChanged(nameof(AppearsWith));
        OnPropertyChanged(nameof(HasAppearsWith));
        OnPropertyChanged(nameof(FaceCount));
        OnPropertyChanged(nameof(CanReviewFaces));
        OnPropertyChanged(nameof(MergeTargets));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(SelectedCoverFaceId));
        OnPropertyChanged(nameof(PhotoIds));
        OnPropertyChanged(nameof(HasAnyPhotos));
        OnPropertyChanged(nameof(ShowNoDatesMessage));
        OnPropertyChanged(nameof(PhotosEmptyTitle));
        OnPropertyChanged(nameof(PhotosEmptyMessage));
        RebuildFaceChoices(OrderMode);
        PublishMergeTargets();
        RefreshCoPersonMarks();
        RebuildRows();
        LoadPortrait();
        LoadCoPersonPortraits();
    }

    private async Task ReloadPeriodAsync(long? selectPhotoId)
    {
        if (_services.Session is null || !Exists)
            return;

        await _periodGate.WaitAsync().ConfigureAwait(true);
        try
        {
            PeriodSnapshot period = await Task.Run(BuildPeriod).ConfigureAwait(true);
            Rows = period.Rows;
            _personYears = period.PersonYears;
            _personUndated = period.PersonUndated;
            RefreshSelectionMarks();
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(HeaderSubtitle));

            await Workspace.ApplyAsync(period.Filter, selectPhotoId).ConfigureAwait(true);

            if (selectPhotoId is null && Grid.Selection.Count == 0 && Grid.Cells.Count > 0)
                Grid.SelectSingle(Grid.Cells[0]);

            PhotoIds = Grid.Cells.Select(cell => cell.PhotoId).ToList();
            OnPropertyChanged(nameof(PhotoIds));
            OnPropertyChanged(nameof(HasPhotos));
            OnPropertyChanged(nameof(HeaderSubtitle));
            OnPropertyChanged(nameof(PhotosEmptyTitle));
            OnPropertyChanged(nameof(PhotosEmptyMessage));
            ApplyGridEmptyState();
        }
        finally
        {
            _periodGate.Release();
        }
    }

    /// <summary>Reconstruye las filas con los recuentos de los chips actuales, sin tocar la rejilla.</summary>
    private void RebuildRows()
    {
        if (!Exists)
            return;

        Rows = BuildRows(BuildYears());
        RefreshSelectionMarks();
        OnPropertyChanged(nameof(Rows));
    }

    private IReadOnlyList<YearBucket> BuildYears() => _services.TryWithDatabase(session =>
    {
        var timeline = new CoreTimeline(session.Db);
        return timeline.Years(BaseFilter()) ?? Array.Empty<YearBucket>();
    }) ?? Array.Empty<YearBucket>();

    private PeriodSnapshot BuildPeriod()
    {
        PeriodSnapshot? period = _services.TryWithDatabase(session =>
        {
            var timeline = new CoreTimeline(session.Db);
            PhotoFilter baseFilter = BaseFilter();
            IReadOnlyList<YearBucket> years = timeline.Years(baseFilter);
            int undated = timeline.Undated(baseFilter);
            var bare = new PhotoFilter { PersonIds = new[] { _personId } };
            IReadOnlyDictionary<int, int> personYears = timeline.Years(bare).ToDictionary(bucket => bucket.Year, bucket => bucket.Count);

            return new PeriodSnapshot(BuildRows(years, undated), PeriodFilter(), personYears, undated);
        });

        return period ?? new PeriodSnapshot(Array.Empty<TimelineRow>(), PeriodFilter(),
            new Dictionary<int, int>(), 0);
    }

    private IReadOnlyList<TimelineRow> BuildRows(IReadOnlyList<YearBucket> years, int undated = -1)
    {
        int undatedCount = undated >= 0 ? undated : PeriodUndated();
        var rows = new List<TimelineRow>
        {
            new()
            {
                Kind = TimelineRowKind.Decade,
                DecadeText = "Todos los años",
                Count = years.Sum(bucket => bucket.Count) + undatedCount,
            },
        };

        if (years.Count == 0)
        {
            if (undatedCount > 0)
                rows.Add(new TimelineRow { Kind = TimelineRowKind.Undated, YearText = "Sin fecha", Count = undatedCount });
            return rows;
        }

        int max = years.Max(bucket => bucket.Count);
        var counts = years.ToDictionary(bucket => bucket.Year, bucket => bucket.Count);
        int firstYear = years[0].Year;
        int lastYear = years[^1].Year;

        for (int decade = firstYear / 10 * 10; decade <= lastYear / 10 * 10; decade += 10)
        {
            int rangeStart = Math.Max(decade, firstYear);
            int rangeEnd = Math.Min(decade + 9, lastYear);
            int total = 0;
            for (int year = rangeStart; year <= rangeEnd; year++)
                total += counts.GetValueOrDefault(year);

            if (total == 0)
            {
                rows.Add(new TimelineRow
                {
                    Kind = TimelineRowKind.EmptyDecade,
                    DecadeText = $"{DecadeLabel.DecadeLabelText(decade)} · sin fotos",
                });
                continue;
            }

            rows.Add(new TimelineRow
            {
                Kind = TimelineRowKind.Decade,
                Decade = decade,
                DecadeText = DecadeLabel.DecadeLabelText(decade),
                Count = total,
            });

            int cursor = rangeStart;
            while (cursor <= rangeEnd)
            {
                int count = counts.GetValueOrDefault(cursor);
                if (count > 0)
                {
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

        if (undatedCount > 0)
            rows.Add(new TimelineRow { Kind = TimelineRowKind.Undated, YearText = "Sin fecha", Count = undatedCount });

        return rows;
    }

    private int PeriodUndated()
    {
        if (_services.Session is null)
            return 0;

        return _services.TryWithDatabase(session => new CoreTimeline(session.Db).Undated(BaseFilter()));
    }

    /// <summary>Marca la fila del periodo elegido y los años de su década.</summary>
    private void RefreshSelectionMarks()
    {
        foreach (TimelineRow row in Rows)
        {
            row.IsSelected = row.Kind switch
            {
                TimelineRowKind.Decade when row.Decade is null => AllYearsSelected,
                TimelineRowKind.Decade => SelectedDecade is int decade && row.Decade == decade,
                TimelineRowKind.Year => SelectedYear is int year && row.Year == year,
                TimelineRowKind.Undated => UndatedSelected,
                _ => false,
            };
            row.IsInSelectedDecade = SelectedDecade is int selected && row.Kind == TimelineRowKind.Year
                && row.Year is int value && value / 10 * 10 == selected;
        }
    }

    /// <summary>Filtro base: la persona más los chips de «aparece con», sin periodo.</summary>
    private PhotoFilter BaseFilter()
    {
        PhotoFilter chips = Filter.Filter;
        var people = new List<long> { _personId };
        foreach (long id in chips.PersonIds)
        {
            if (!people.Contains(id))
                people.Add(id);
        }

        return chips with
        {
            PersonIds = people.ToArray(),
            PeopleMode = PeopleMode.All,
            YearFrom = null,
            YearTo = null,
            Undated = false,
        };
    }

    /// <summary>Filtro de la rejilla: el base más el periodo elegido.</summary>
    private PhotoFilter PeriodFilter()
    {
        PhotoFilter filter = BaseFilter();
        if (AllYearsSelected)
            return filter;
        if (UndatedSelected)
            return filter with { Undated = true };
        if (SelectedYear is int year)
            return filter with { YearFrom = year, YearTo = year };
        if (SelectedDecade is int decade)
            return filter with { YearFrom = decade, YearTo = decade + 9 };
        return filter;
    }

    /// <summary>Recuento del periodo sin chips: el «N» de «x de N fotos».</summary>
    private int PeriodTotal()
    {
        if (AllYearsSelected)
            return _personYears.Values.Sum() + _personUndated;
        if (UndatedSelected)
            return _personUndated;
        if (SelectedYear is int year)
            return _personYears.GetValueOrDefault(year);
        if (SelectedDecade is int decade)
        {
            int total = 0;
            for (int candidate = decade; candidate <= decade + 9; candidate++)
                total += _personYears.GetValueOrDefault(candidate);
            return total;
        }

        return 0;
    }

    private void ApplyGridEmptyState()
    {
        if (!Grid.IsEmpty)
            return;

        if (!HasAnyPhotos)
        {
            Grid.EmptyTitle = "Todavía no hay fotos de esta persona";
            Grid.EmptyMessage = "Cuando confirmes sus caras en las fotos, aparecerán aquí.";
            Grid.EmptyHasFilters = false;
        }
        else if (SelectedYear is not null || SelectedDecade is not null || UndatedSelected)
        {
            Grid.EmptyTitle = "Ninguna foto cumple estos filtros";
            Grid.EmptyMessage = "Prueba a quitar alguno o elige otro año en la columna de la izquierda.";
            Grid.EmptyHasFilters = true;
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        if (Info.IsDataOpen)
            return;

        // La selección forma parte del paso actual del historial (sin apilar).
        OnPropertyChanged(nameof(PhotoIds));
    }

    // ------------------------------------------------------------------ Retratos de «aparece con»

    private void LoadCoPersonPortraits()
    {
        if (System.Windows.Application.Current is null || AppearsWith.Count == 0 || _services.Session is null)
            return;

        ThumbnailLoader? loader = Thumbs;
        if (loader is null)
            return;

        var targets = AppearsWith
            .Select(co => (Card: co, Cover: _coverByPerson.TryGetValue(co.PersonId, out PersonCover? cover)
                ? cover
                : new PersonCover(null, null)))
            .ToList();
        _ = FillCoPersonPortraitsAsync(loader, targets);
    }

    private async Task FillCoPersonPortraitsAsync(ThumbnailLoader loader,
        IReadOnlyList<(CoPersonCard Card, PersonCover Cover)> targets)
    {
        var updated = new List<CoPersonCard>(targets.Count);
        foreach ((CoPersonCard card, PersonCover cover) in targets)
        {
            BitmapSource? portrait = null;
            if (cover.FaceId is long face)
            {
                try
                {
                    portrait = await Task.Run(() => loader.GetPortrait(face, cover.Crop)).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo cargar el retrato de la persona {card.PersonId}: {ex.Message}");
                }
            }

            updated.Add(new CoPersonCard(card.PersonId, card.Name, card.SharedPhotos, portrait)
            {
                IsActive = card.IsActive,
            });
        }

        AppearsWith = updated;
        OnPropertyChanged(nameof(AppearsWith));
        OnPropertyChanged(nameof(HasAppearsWith));
        RefreshCoPersonMarks();
    }

    /// <summary>Carga el retrato de portada si la cara o el encuadre han cambiado.</summary>
    public void LoadPortrait()
    {
        if (_coverFaceId is not long faceId || _services.Session is null)
            return;

        if (Portrait is not null && _portraitFaceId == faceId && Nullable.Equals(_portraitCrop, _coverCrop))
            return;

        ThumbnailLoader loader;
        try
        {
            loader = _services.Thumbs;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        // El retrato anterior se mantiene hasta que llegue el nuevo: evita el parpadeo de iniciales.
        _pendingPortrait = LoadPortraitAsync(loader, faceId, _coverCrop);
    }

    private async Task LoadPortraitAsync(ThumbnailLoader loader, long faceId, CoverCrop? crop)
    {
        try
        {
            BitmapSource? portrait = await Task.Run(() => loader.GetPortrait(faceId, crop)).ConfigureAwait(true);
            if (portrait is not null && _coverFaceId == faceId && Nullable.Equals(_coverCrop, crop))
            {
                Portrait = portrait;
                _portraitFaceId = faceId;
                _portraitCrop = crop;
                OnPropertyChanged(nameof(Portrait));
                OnPropertyChanged(nameof(HasPortrait));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar el retrato de la persona {_personId}: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ Candidatas a retrato

    /// <summary>
    /// Reordena las candidatas según <see cref="OrderMode"/>, aplica la variedad por carpeta y
    /// publica la tanda visible, cargando sus recortes.
    /// </summary>
    private void RebuildFaceChoices(FaceOrder order)
    {
        List<CoverCandidate> ordered = OrderCandidates(order);
        if (order == FaceOrder.Quality)
            ordered = ApplyVariety(ordered);

        _allFaceChoices = BuildFaceChoices(ordered, _coverFaceId);
        _visibleFaceCount = Math.Min(FaceChoicePage, _allFaceChoices.Count);
        PublishFaceChoices();
        LoadFaceCrops();
    }

    private List<CoverCandidate> OrderCandidates(FaceOrder order)
    {
        List<CoverCandidate> confirmed = _candidates.Where(candidate => !candidate.IsUnconfirmed).ToList();
        List<CoverCandidate> suggested = _candidates
            .Where(candidate => candidate.IsUnconfirmed)
            .OrderByDescending(candidate => candidate.SuggestedScore ?? 0)
            .ThenBy(candidate => candidate.FaceId)
            .ToList();

        List<CoverCandidate> rest;
        if (order == FaceOrder.Date)
        {
            rest = confirmed
                .OrderBy(candidate => candidate.SortKey is null)
                .ThenBy(candidate => candidate.SortKey, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.FaceId)
                .ToList();
        }
        else
        {
            rest = confirmed
                .OrderByDescending(candidate => candidate.Quality)
                .ThenBy(candidate => candidate.SortKey is null)
                .ThenBy(candidate => candidate.SortKey, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.FaceId)
                .ToList();
        }

        var ordered = new List<CoverCandidate>(_candidates.Count);
        CoverCandidate? current = confirmed.FirstOrDefault(candidate => candidate.FaceId == _coverFaceId);
        if (current is not null)
            ordered.Add(current);
        ordered.AddRange(rest.Where(candidate => candidate.FaceId != _coverFaceId));
        ordered.AddRange(suggested);
        return ordered;
    }

    private List<CoverCandidate> ApplyVariety(List<CoverCandidate> ordered)
    {
        var result = new List<CoverCandidate>(ordered.Count);
        var deferred = new List<CoverCandidate>();
        var perFolder = new Dictionary<long, int>();

        foreach (CoverCandidate candidate in ordered)
        {
            if (candidate.IsUnconfirmed)
            {
                deferred.Add(candidate);
                continue;
            }

            bool pinned = candidate.FaceId == _coverFaceId;
            bool room = perFolder.GetValueOrDefault(candidate.FolderId) < MaxFacesPerFolderOnFirstPage;
            if (pinned || (result.Count < FaceChoicePage && room))
            {
                result.Add(candidate);
                perFolder[candidate.FolderId] = perFolder.GetValueOrDefault(candidate.FolderId) + 1;
            }
            else
            {
                deferred.Add(candidate);
            }
        }

        if (result.Count < FaceChoicePage)
        {
            int needed = FaceChoicePage - result.Count;
            List<CoverCandidate> fill = deferred.Take(needed).ToList();
            result.AddRange(fill);
            deferred.RemoveRange(0, fill.Count);
        }

        result.AddRange(deferred);
        return result;
    }

    private void PublishFaceChoices()
    {
        FaceChoices = _visibleFaceCount >= _allFaceChoices.Count
            ? _allFaceChoices
            : _allFaceChoices.Take(_visibleFaceCount).ToList();

        int remaining = _allFaceChoices.Count - _visibleFaceCount;
        ShowMoreText = remaining <= 0
            ? null
            : remaining > FaceChoicePage
                ? $"Ver {FaceChoicePage} más (quedan {remaining})"
                : $"Ver las {remaining} que quedan";

        OnPropertyChanged(nameof(FaceChoices));
        OnPropertyChanged(nameof(HasFaceChoices));
        OnPropertyChanged(nameof(HasMoreFaces));
        OnPropertyChanged(nameof(ShowMoreText));
        OnPropertyChanged(nameof(CoverChooserTitle));
        OnPropertyChanged(nameof(CoverChooserSubtitle));
        OnPropertyChanged(nameof(NoFaceChoicesMessage));
    }

    private static List<FaceChoice> BuildFaceChoices(IReadOnlyList<CoverCandidate> candidates, long? coverFaceId)
    {
        var choices = new List<FaceChoice>(candidates.Count);
        foreach (CoverCandidate candidate in candidates)
        {
            string toolTip = candidate.IsUnconfirmed
                ? $"{candidate.FileName} · {candidate.When} · sin confirmar"
                : $"{candidate.FileName} · {candidate.When}";
            string accessibleName = $"Cara de {candidate.FileName}, {candidate.When}";
            choices.Add(new FaceChoice(candidate.FaceId, candidate.FaceId == coverFaceId, toolTip, accessibleName,
                candidate.YearText, candidate.IsUnconfirmed));
        }

        return choices;
    }

    private List<CoverCandidate> ReadCoverCandidates(Catalog catalog)
    {
        Dictionary<long, string> folderNames = catalog.GetFolders()
            .ToDictionary(folder => folder.Id, folder => folder.Name);
        List<Face> confirmed = catalog.GetFaces(new FaceQuery(PersonId: _personId, State: FaceState.Confirmed))
            .Where(face => HasValidRect(face.Rect))
            .ToList();
        List<Face> suggested = confirmed.Count < MinimumConfirmedFaces
            ? ReadSuggestedFaces(catalog)
            : new List<Face>();

        IReadOnlyDictionary<long, Photo> photos = catalog.GetPhotosByIds(
            confirmed.Concat(suggested).Select(face => face.PhotoId).Distinct().ToList());

        var candidates = new List<CoverCandidate>(confirmed.Count + suggested.Count);
        foreach (Face face in confirmed)
            candidates.Add(DescribeCandidate(photos, folderNames, face, isUnconfirmed: false));
        foreach (Face face in suggested)
            candidates.Add(DescribeCandidate(photos, folderNames, face, isUnconfirmed: true));
        return candidates;
    }

    private List<Face> ReadSuggestedFaces(Catalog catalog)
    {
        var suggested = new List<Face>();
        FaceQuery query = new(State: FaceState.Unconfirmed, HasPerson: false, SuggestedPersonId: _personId);
        foreach (Face face in catalog.GetFaces(query))
        {
            if (face.SuggestedScore is not double score
                || score < SuggestedMinimumScore
                || !HasValidRect(face.Rect))
            {
                continue;
            }

            suggested.Add(face);
        }

        return suggested;
    }

    private static CoverCandidate DescribeCandidate(IReadOnlyDictionary<long, Photo> photos,
        IReadOnlyDictionary<long, string> folderNames, Face face, bool isUnconfirmed)
    {
        Photo? photo = photos.TryGetValue(face.PhotoId, out Photo? found) ? found : null;
        string fileName = photo?.FileName ?? string.Empty;
        string? sortKey = null;
        string when = "Sin fecha";
        string? yearText = null;

        if (photo is not null && EffectiveDate.FromTaken(photo.Taken) is { } taken)
        {
            if (EffectiveDate.TryParseTaken(photo.Taken, out DateTime parsed))
                sortKey = parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            when = taken.Precision == DatePrecision.Year
                ? taken.Year.ToString(CultureInfo.InvariantCulture)
                : MonthYearText(taken.Month, taken.Year);
            yearText = taken.Year.ToString(CultureInfo.InvariantCulture);
        }
        else if (photo is not null
            && folderNames.TryGetValue(photo.FolderId, out string? folderName)
            && FolderDate.TryParse(folderName) is { } folderDate)
        {
            sortKey = folderDate.SortKey;
            when = folderDate.Precision == DatePrecision.Year
                ? folderDate.Year.ToString(CultureInfo.InvariantCulture)
                : MonthYearText(folderDate.Month, folderDate.Year);
            yearText = folderDate.Year.ToString(CultureInfo.InvariantCulture);
        }

        long folderId = photo?.FolderId ?? 0;
        double quality = photo is null
            ? PortraitScore.InvalidScore
            : PortraitScore.Compute(
                (int)Math.Round(face.Rect.W * photo.Width),
                (int)Math.Round(face.Rect.H * photo.Height),
                face.DetScore);

        return new CoverCandidate(face.Id, sortKey, fileName, when, folderId, quality,
            face.SuggestedScore, isUnconfirmed, yearText);
    }

    private static bool HasValidRect(NormRect rect) => rect.W > 0 && rect.H > 0;

    private static string MonthYearText(int month, int year) =>
        month is >= 1 and <= 12
            ? $"{Spanish.DateTimeFormat.MonthNames[month - 1]} de {year}"
            : year.ToString(CultureInfo.InvariantCulture);

    private void LoadFaceCrops()
    {
        if (!IsChoosingCover)
            return;

        if (System.Windows.Application.Current is null || _services.Session is null)
            return;

        ThumbnailLoader? loader = Thumbs;
        if (loader is null)
            return;

        List<FaceChoice> pending = FaceChoices.Where(choice => choice.Crop is null).ToList();
        if (pending.Count == 0)
            return;

        CancelFaceCropLoads();
        var cts = new CancellationTokenSource();
        _faceCropCts = cts;
        _ = FillFaceCropsAsync(loader, pending, cts.Token);
    }

    private async Task FillFaceCropsAsync(ThumbnailLoader loader, IReadOnlyList<FaceChoice> choices,
        CancellationToken token)
    {
        foreach (FaceChoice choice in choices)
        {
            if (token.IsCancellationRequested)
                return;

            try
            {
                BitmapSource? crop = await Task.Run(() => loader.GetFaceCrop(choice.FaceId), token).ConfigureAwait(true);
                if (!token.IsCancellationRequested && crop is not null)
                    choice.Crop = crop;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo cargar el recorte de la cara {choice.FaceId}: {ex.Message}");
            }
        }
    }

    private void CancelFaceCropLoads()
    {
        _faceCropCts?.Cancel();
        _faceCropCts = null;
    }

    // ------------------------------------------------------------------ Apoyo

    private void PublishMergeTargets()
    {
        string text = MergeQuery?.Trim() ?? string.Empty;
        MergeTargetsFiltered = text.Length == 0
            ? MergeTargets
            : MergeTargets.Where(person => Normalize(person.Name).Contains(Normalize(text), StringComparison.Ordinal)).ToList();
        OnPropertyChanged(nameof(MergeTargetsFiltered));
        OnPropertyChanged(nameof(HasMergeMatches));
    }

    private static string Normalize(string value)
    {
        string decomposed = value.Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    private void NotifyMissing()
    {
        if (_missingNotified)
            return;

        _missingNotified = true;
        Missing?.Invoke(this, EventArgs.Empty);
    }

    private void ReportReadOnly(string action)
    {
        string reason = _services.Session?.ReadOnlyReason ?? "la colección está en solo lectura";
        _services.Dialogs.ShowError($"No puedo {action}",
            $"La colección no admite cambios ahora mismo ({reason}). " +
            "Vuelve a abrirla cuando puedas escribir en ella.");
    }

    private IReadOnlyList<long> QueryPhotos(CollectionSession session)
    {
        var filter = new PhotoFilter { PersonIds = new[] { _personId } };
        return new PhotoQuery(session.Db).Run(filter, PhotoSort.DateAsc);
    }

    private void UndoLast()
    {
        if (!_services.TryWithDatabase(session => session.Db.Undo.Undo()))
            return;

        _services.RaiseFacesChanged();
    }

    private static int? ParseYear(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int year) ? year : null;

    private static string CountText(int count) =>
        count == 1 ? "1 cara" : $"{count.ToString("N0", Spanish)} caras";

    private static string PhotosText(int count) =>
        count == 1 ? "1 foto" : $"{count.ToString("N0", Spanish)} fotos";

    private Task<bool> RunDatabaseAsync(Action<CollectionSession> action)
    {
        if (System.Windows.Application.Current is null)
            return Task.FromResult(_services.TryWithDatabase(action));

        return Task.Run(() => _services.TryWithDatabase(action));
    }

    private async Task<T?> RunDatabaseAsync<T>(Func<CollectionSession, T> func)
    {
        if (System.Windows.Application.Current is null)
            return _services.TryWithDatabase(func);

        return await Task.Run(() => _services.TryWithDatabase(func)).ConfigureAwait(true);
    }

    /// <summary>Suelta la rejilla y la vista previa al descargar la ficha.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.PhotosChanged -= OnPhotosChanged;
        _photosCoalescer.Dispose();
        Workspace.Dispose();
    }

    /// <summary>La vista avisa de que la ficha se muestra u oculta; al mostrarse rehace lo pendiente.</summary>
    internal bool SetActive(bool active)
    {
        IsActive = active;
        if (!active || !_photosDirty)
            return false;

        _photosDirty = false;
        _pendingPhotos = ReloadAsync();
        BackgroundTask.Run(_pendingPhotos, _services, "No puedo actualizar la persona",
            "La ficha no se ha podido actualizar con los datos nuevos");
        return true;
    }

    /// <summary>
    /// Relee años, recuentos y fotos de la persona cuando cambia alguna foto: una fecha nueva puede
    /// mover una foto de año o cambiar el periodo. El aviso puede llegar de un hilo de fondo.
    /// </summary>
    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids) =>
        _services.Post(() =>
        {
            if (_disposed)
                return;

            _photosDirty = true;
            if (!IsActive)
                return;

            _photosCoalescer.Schedule(async () =>
            {
                if (_disposed || !IsActive)
                    return;

                _photosDirty = false;
                // La foto actual se conserva como selección al rehacer el periodo.
                _restorePhotoId = Grid.Current?.PhotoId ?? _restorePhotoId;
                await ReloadAsync().ConfigureAwait(true);
            });
            _pendingPhotos = _photosCoalescer.Pending;
            BackgroundTask.Run(_pendingPhotos, _services, "No puedo actualizar la persona",
                "La ficha no se ha podido actualizar con los datos nuevos");
        });

    /// <summary>Cara y encuadre de portada de una persona.</summary>
    private sealed record PersonCover(long? FaceId, CoverCrop? Crop);

    /// <summary>Estado recién leído de la base, listo para aplicar en el hilo de interfaz.</summary>
    private sealed record Snapshot(
        Person? Person,
        IReadOnlyList<YearBucket> Years,
        IReadOnlyList<CoPersonCard> CoPersons,
        IReadOnlyList<long> PhotoIds,
        IReadOnlyList<CoverCandidate> FaceCandidates,
        IReadOnlyList<Person> MergeTargets,
        long? CoverFaceId,
        Dictionary<long, PersonCover> CoverByPerson,
        CoverCrop? CoverCrop,
        int FaceCount,
        int AllPhotoCount)
    {
        /// <summary>Instantánea de una persona que ya no existe.</summary>
        public static Snapshot Missing { get; } = new(
            null, Array.Empty<YearBucket>(), Array.Empty<CoPersonCard>(), Array.Empty<long>(),
            Array.Empty<CoverCandidate>(), Array.Empty<Person>(), null, new Dictionary<long, PersonCover>(), null, 0, 0);
    }

    /// <summary>Filas y filtro del periodo, ya leídos de la base.</summary>
    private sealed record PeriodSnapshot(
        IReadOnlyList<TimelineRow> Rows,
        PhotoFilter Filter,
        IReadOnlyDictionary<int, int> PersonYears,
        int PersonUndated);

    /// <summary>
    /// Cara candidata a retrato con lo necesario para ordenarla y describirla: su clave de fecha,
    /// su carpeta, su puntuación de calidad, el año y si está sin confirmar.
    /// </summary>
    private sealed record CoverCandidate(long FaceId, string? SortKey, string FileName, string When,
        long FolderId, double Quality, double? SuggestedScore, bool IsUnconfirmed, string? YearText);
}
