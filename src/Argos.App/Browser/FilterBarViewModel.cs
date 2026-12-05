using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using Argos.App.Negatives;
using Argos.App.Shell;
using Argos.Core.Audio;
using CoreAudioNotes = Argos.Core.Audio.AudioNotes;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// Barra de filtros: la caja de búsqueda unificada, sus sugerencias y los chips activos.
/// Los chips son la única verdad del filtro; <see cref="FilterChanged"/> avisa a la rejilla.
/// </summary>
public partial class FilterBarViewModel : ObservableObject
{
    private const int MaxSuggestionsPerGroup = 5;

    /// <summary>Personas frecuentes que ofrece la búsqueda vacía (tarea 39 §2.4).</summary>
    private const int FrequentPeopleCount = 8;

    /// <summary>Lugares frecuentes que ofrece la búsqueda vacía (tarea 39 §2.4).</summary>
    private const int FrequentPlacesCount = 5;

    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private System.Windows.Threading.DispatcherTimer? _searchDebounce;
    private int _suggestionVersion;
    private readonly List<long> _personIds = new();
    private readonly List<Pick> _picks = new();
    private readonly List<ColorLabel> _colors = new();

    private readonly List<string> _folderRelPaths = new();
    private readonly List<string> _rollFolders = new();
    private string? _rollLabel;
    private bool _includeSubfolders = true;
    private int? _minRating;
    private int? _yearFrom;
    private int? _yearTo;
    private bool _undated;
    private long? _placeId;
    private bool? _hasUnnamedFaces;
    private bool? _hasNote;
    private bool? _hasAudio;
    private string? _text;
    private string? _contentQuery;
    private string? _contentError;
    private long? _similarPhotoId;
    private string? _similarLabel;
    private readonly Dictionary<long, string> _savedFilterJsons = new();

    /// <summary>Crea la barra de filtros sobre el estado compartido.</summary>
    public FilterBarViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ReloadSavedFilters();
    }

    /// <summary>Texto de la caja de búsqueda unificada.</summary>
    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>Modo de combinación de personas («todas» / «alguna»), visible con 2+ personas.</summary>
    [ObservableProperty]
    private PeopleMode peopleMode = PeopleMode.All;

    /// <summary>
    /// El grupo de marcas enseña «caras sin nombre» solo en modo organizar; en modo visor queda
    /// solo la nota (tarea 39 §2.8). Lo fija la pantalla al abrir el espacio de trabajo.
    /// </summary>
    [ObservableProperty]
    private bool showUnnamedFacesFilter = true;

    /// <summary>Sugerencias al escribir: personas, carpetas, lugares, años y las dos de búsqueda.</summary>
    public IReadOnlyList<SearchSuggestion> Suggestions { get; private set; } = Array.Empty<SearchSuggestion>();

    /// <summary>Chips de filtro activos.</summary>
    public ObservableCollection<FilterChip> Chips { get; } = new();

    /// <summary>Filtro combinado que representan los chips.</summary>
    public PhotoFilter Filter => new()
    {
        FolderRelPath = _folderRelPaths.Count == 1 ? _folderRelPaths[0] : null,
        FolderRelPaths = _folderRelPaths.ToArray(),
        RollFolders = _rollFolders.ToArray(),
        RollLabel = _rollLabel,
        IncludeSubfolders = _includeSubfolders,
        PersonIds = _personIds.ToArray(),
        PeopleMode = PeopleMode,
        MinRating = _minRating,
        Picks = _picks.ToArray(),
        Colors = _colors.ToArray(),
        YearFrom = _yearFrom,
        YearTo = _yearTo,
        Undated = _undated,
        PlaceId = _placeId,
        HasUnnamedFaces = _hasUnnamedFaces,
        HasNote = _hasNote,
        HasAudio = _hasAudio,
        Text = string.IsNullOrWhiteSpace(_text) ? null : _text,
    };

    /// <summary>Consulta de búsqueda por contenido activa, o null.</summary>
    public string? ContentQuery => _contentQuery;

    /// <summary>Foto de la que se buscan parecidas («Más como esta»), o null.</summary>
    public long? SimilarPhotoId => _similarPhotoId;

    /// <summary>Con dos o más personas en el filtro se muestra el conmutador todas / alguna.</summary>
    public bool ShowPeopleMode => _personIds.Count >= 2;

    /// <summary>El filtro exige todas las personas (conmutador «todas»).</summary>
    public bool PeopleModeAll
    {
        get => PeopleMode == PeopleMode.All;
        set
        {
            if (value)
                PeopleMode = PeopleMode.All;
        }
    }

    /// <summary>El filtro exige alguna de las personas (conmutador «alguna»).</summary>
    public bool PeopleModeAny
    {
        get => PeopleMode == PeopleMode.Any;
        set
        {
            if (value)
                PeopleMode = PeopleMode.Any;
        }
    }

    /// <summary>Se dispara cuando cambia cualquier parte del filtro.</summary>
    public event EventHandler? FilterChanged;

    /// <summary>Estrellas mínimas (1..5) o null; clic en la estrella k pide «al menos k».</summary>
    public int? MinRating
    {
        get => _minRating;
        set
        {
            int? normalized = value is >= 1 and <= 5 ? value : null;
            if (_minRating == normalized)
                return;
            _minRating = normalized;
            NotifyFilterChanged();
        }
    }

    /// <summary>La decisión «rechazadas» está marcada.</summary>
    public bool PickRejected
    {
        get => _picks.Contains(Pick.Rejected);
        set => SetPick(Pick.Rejected, value);
    }

    /// <summary>La decisión «pendientes» está marcada.</summary>
    public bool PickPending
    {
        get => _picks.Contains(Pick.Pending);
        set => SetPick(Pick.Pending, value);
    }

    /// <summary>La decisión «aceptadas» está marcada.</summary>
    public bool PickAccepted
    {
        get => _picks.Contains(Pick.Accepted);
        set => SetPick(Pick.Accepted, value);
    }

    /// <summary>El color rojo está marcado.</summary>
    public bool ColorRed
    {
        get => _colors.Contains(ColorLabel.Red);
        set => SetColor(ColorLabel.Red, value);
    }

    /// <summary>El color naranja está marcado.</summary>
    public bool ColorOrange
    {
        get => _colors.Contains(ColorLabel.Orange);
        set => SetColor(ColorLabel.Orange, value);
    }

    /// <summary>El color amarillo está marcado.</summary>
    public bool ColorYellow
    {
        get => _colors.Contains(ColorLabel.Yellow);
        set => SetColor(ColorLabel.Yellow, value);
    }

    /// <summary>El color verde está marcado.</summary>
    public bool ColorGreen
    {
        get => _colors.Contains(ColorLabel.Green);
        set => SetColor(ColorLabel.Green, value);
    }

    /// <summary>El color azul está marcado.</summary>
    public bool ColorBlue
    {
        get => _colors.Contains(ColorLabel.Blue);
        set => SetColor(ColorLabel.Blue, value);
    }

    /// <summary>El color magenta está marcado.</summary>
    public bool ColorMagenta
    {
        get => _colors.Contains(ColorLabel.Magenta);
        set => SetColor(ColorLabel.Magenta, value);
    }

    /// <summary>El color gris está marcado.</summary>
    public bool ColorGray
    {
        get => _colors.Contains(ColorLabel.Gray);
        set => SetColor(ColorLabel.Gray, value);
    }

    /// <summary>El color negro está marcado.</summary>
    public bool ColorBlack
    {
        get => _colors.Contains(ColorLabel.Black);
        set => SetColor(ColorLabel.Black, value);
    }

    /// <summary>El color blanco está marcado.</summary>
    public bool ColorWhite
    {
        get => _colors.Contains(ColorLabel.White);
        set => SetColor(ColorLabel.White, value);
    }

    /// <summary>Exige fotos con caras sin nombre (grupo de marcas, solo organizar).</summary>
    public bool HasUnnamedFaces
    {
        get => _hasUnnamedFaces == true;
        set
        {
            bool? normalized = value ? true : null;
            if (_hasUnnamedFaces == normalized)
                return;
            _hasUnnamedFaces = normalized;
            NotifyFilterChanged();
        }
    }

    /// <summary>Exige fotos con nota de texto (grupo de marcas).</summary>
    public bool HasNote
    {
        get => _hasNote == true;
        set
        {
            bool? normalized = value ? true : null;
            if (_hasNote == normalized)
                return;
            _hasNote = normalized;
            NotifyFilterChanged();
        }
    }

    /// <summary>Exige fotos con grabación de audio (grupo de marcas).</summary>
    public bool HasAudio
    {
        get => _hasAudio == true;
        set
        {
            bool? normalized = value ? true : null;
            if (_hasAudio == normalized)
                return;
            _hasAudio = normalized;
            NotifyFilterChanged();
        }
    }

    /// <summary>El grupo de estrellas tiene un valor marcado.</summary>
    public bool IsRatingActive => _minRating is not null;

    /// <summary>El grupo de escoger tiene alguna decisión marcada.</summary>
    public bool IsPickActive => _picks.Count > 0;

    /// <summary>El grupo de color tiene algún color marcado.</summary>
    public bool IsColorActive => _colors.Count > 0;

    /// <summary>El grupo de marcas tiene caras sin nombre, nota o grabación.</summary>
    public bool IsMarksActive => _hasUnnamedFaces == true || _hasNote == true || _hasAudio == true;

    /// <summary>Hay algún grupo activo o algún chip: «Quitar todos los filtros» se habilita.</summary>
    public bool HasAnyFilter => IsRatingActive || IsPickActive || IsColorActive || IsMarksActive || Chips.Count > 0;

    /// <summary>Identificador del filtro guardado igual al filtro actual, o null (menú de guardados).</summary>
    public long? MatchingSavedFilterId { get; private set; }

    /// <summary>Filtros guardados de la colección.</summary>
    public IReadOnlyList<(long Id, string Name)> SavedFilters { get; private set; } = Array.Empty<(long, string)>();

    /// <summary>Hay sugerencias de carrete: el pie del desplegable explica Intro y Ctrl+Intro.</summary>
    public bool HasRollSuggestions => Suggestions.Any(suggestion => suggestion.Kind == "roll");

    /// <summary>Aplica una sugerencia como chip y vacía la caja de búsqueda.</summary>
    public void Accept(SearchSuggestion suggestion) => Accept(suggestion, openPhotos: false);

    /// <summary>
    /// Aplica una sugerencia. En un carrete, <paramref name="openPhotos"/> es Ctrl+Intro o Ctrl+clic:
    /// abre sus fotos en Carpetas en vez de su ficha.
    /// </summary>
    public void Accept(SearchSuggestion suggestion, bool openPhotos)
    {
        if (suggestion is null)
            return;

        switch (suggestion.Kind)
        {
            case "transcript" when suggestion.Value is TranscriptHit hit:
                _services.Navigation.ToAudioNotes(new AudioNotesNavigation
                {
                    RecordingId = hit.RecordingId,
                    PhotoId = hit.PhotoId,
                    StartMs = hit.StartMs,
                });
                SearchText = string.Empty;
                return;
            case "transcripts_all":
                _services.Navigation.ToAudioNotes(new AudioNotesNavigation { Text = (string)suggestion.Value });
                SearchText = string.Empty;
                return;
            case "roll":
                AcceptRoll(suggestion, openPhotos);
                return;
            case "film":
            case "camera":
                SetRollFilter(suggestion.Kind, (string)suggestion.Value);
                break;
            case "person":
                AddPerson((long)suggestion.Value);
                break;
            case "folder":
                SetFolders(new[] { (string)suggestion.Value }, includeSubfolders: true);
                break;
            case "place":
                SetPlace((long)suggestion.Value);
                break;
            case "year":
                SetYears((int)suggestion.Value, (int)suggestion.Value);
                break;
            case "content":
                _contentQuery = (string)suggestion.Value;
                break;
            case "text":
                _text = (string)suggestion.Value;
                break;
        }

        SearchText = string.Empty;
        NotifyFilterChanged();
    }

    private void AcceptRoll(SearchSuggestion suggestion, bool openPhotos)
    {
        NegativesService? negatives = _services.Negatives;
        if (negatives is null)
            return;

        string id = (string)suggestion.Value;
        RollLink? roll = negatives.Snapshot.Rolls.FirstOrDefault(item => item.Id == id);
        if (openPhotos)
        {
            if (roll?.FolderRelPath is { } folder)
            {
                _services.Navigation.ToBrowser(new BrowserNavigation
                {
                    Filter = new PhotoFilter { FolderRelPaths = [folder] },
                });
            }
            else
            {
                negatives.OpenRoll(id);
            }
        }
        else
        {
            negatives.OpenRoll(id);
        }

        SearchText = string.Empty;
    }

    private void SetRollFilter(string kind, string value)
    {
        _rollFolders.Clear();
        NegativesService? negatives = _services.Negatives;
        if (negatives is not null)
        {
            foreach (RollLink roll in negatives.Snapshot.Rolls)
            {
                string candidate = kind == "film" ? roll.Film : roll.Camera;
                if (roll.State != RollLinkState.Linked || roll.FolderRelPath is null ||
                    !string.Equals(candidate.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!_rollFolders.Contains(roll.FolderRelPath, StringComparer.OrdinalIgnoreCase))
                    _rollFolders.Add(roll.FolderRelPath);
            }
        }

        _rollLabel = kind == "film" ? $"Película: {value}" : $"Cámara: {value}";
    }

    /// <summary>Quita el chip indicado.</summary>
    public void RemoveChip(string key)
    {
        if (string.IsNullOrEmpty(key))
            return;

        if (key.StartsWith("person:", StringComparison.Ordinal) &&
            long.TryParse(key.Substring("person:".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long personId))
        {
            _personIds.Remove(personId);
        }
        else
        {
            switch (key)
            {
                case "rating":
                    _minRating = null;
                    break;
                case "pick":
                    _picks.Clear();
                    break;
                case "color":
                    _colors.Clear();
                    break;
                case "years":
                    _yearFrom = null;
                    _yearTo = null;
                    break;
                case "undated":
                    _undated = false;
                    break;
                case "place":
                    _placeId = null;
                    break;
                case "faces":
                    _hasUnnamedFaces = null;
                    break;
                case "note":
                    _hasNote = null;
                    break;
                case "audio":
                    _hasAudio = null;
                    break;
                case "content":
                    _contentQuery = null;
                    _contentError = null;
                    break;
                case "similar":
                    _similarPhotoId = null;
                    _similarLabel = null;
                    break;
                case "text":
                    _text = null;
                    break;
                case "roll:":
                    _rollFolders.Clear();
                    _rollLabel = null;
                    break;
                default:
                    return;
            }
        }

        NotifyFilterChanged();
        OnPropertyChanged(nameof(ShowPeopleMode));
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Quita todos los filtros de la barra (estrellas, escoger, color, marcas, personas, lugares,
    /// años, sin fecha, texto y parecidas) sin tocar el ámbito: la carpeta elegida en el árbol de
    /// Carpetas. En la Línea temporal el ámbito (el año o la década del histograma) vive en su
    /// propio ViewModel, no aquí (tarea 39 §2.6).
    /// </summary>
    public void ClearAll()
    {
        _personIds.Clear();
        _picks.Clear();
        _colors.Clear();
        _minRating = null;
        _yearFrom = null;
        _yearTo = null;
        _undated = false;
        _placeId = null;
        _hasUnnamedFaces = null;
        _hasNote = null;
        _hasAudio = null;
        _text = null;
        _contentQuery = null;
        _contentError = null;
        _similarPhotoId = null;
        _similarLabel = null;
        _rollFolders.Clear();
        _rollLabel = null;

        NotifyFilterChanged();
        OnPropertyChanged(nameof(ShowPeopleMode));
    }

    /// <summary>Filtra por las fotos parecidas a la indicada («Más como esta»); ver <see cref="SimilarPhotoId"/>.</summary>
    public void SetSimilarTo(long photoId, string label)
    {
        _similarPhotoId = photoId;
        _similarLabel = label;
        _contentQuery = null;
        _contentError = null;
        NotifyFilterChanged();
    }

    /// <summary>Marca el chip de contenido en estado de error, o lo limpia con null.</summary>
    public void SetContentError(string? message)
    {
        if (string.Equals(_contentError, message, StringComparison.Ordinal))
            return;

        _contentError = message;
        RebuildChips();
        OnPropertyChanged(nameof(Chips));
    }

    /// <summary>
    /// Fija varias carpetas a la vez como ámbito (selección múltiple del árbol, tarea 31). La lista
    /// vacía equivale a toda la colección.
    /// </summary>
    public void SetFolders(IReadOnlyList<string> relPaths, bool includeSubfolders)
    {
        _folderRelPaths.Clear();
        if (relPaths is not null)
        {
            foreach (string path in relPaths)
            {
                if (!string.IsNullOrEmpty(path) && !_folderRelPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    _folderRelPaths.Add(path);
            }
        }

        _includeSubfolders = includeSubfolders;
        NotifyFilterChanged();
    }

    /// <summary>Fija el rango de años desde la línea temporal.</summary>
    public void SetYears(int? from, int? to)
    {
        _yearFrom = from;
        _yearTo = to;
        _undated = false;
        NotifyFilterChanged();
    }

    /// <summary>Filtra las fotos sin fecha (EXIF ni carpeta).</summary>
    public void SetUndated(bool undated)
    {
        _undated = undated;
        if (undated)
        {
            _yearFrom = null;
            _yearTo = null;
        }

        NotifyFilterChanged();
    }

    /// <summary>Añade una persona al filtro.</summary>
    public void AddPerson(long personId)
    {
        if (!_personIds.Contains(personId))
            _personIds.Add(personId);
        NotifyFilterChanged();
        OnPropertyChanged(nameof(ShowPeopleMode));
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Fija las estrellas mínimas; null = cualquiera.</summary>
    public void SetMinRating(int? rating)
    {
        _minRating = rating is >= 1 and <= 5 ? rating : null;
        NotifyFilterChanged();
    }

    /// <summary>Fija las decisiones aceptadas; vacío = cualquiera.</summary>
    public void SetPicks(IEnumerable<Pick> picks)
    {
        _picks.Clear();
        _picks.AddRange(picks.Distinct());
        NotifyFilterChanged();
    }

    /// <summary>Fija los colores aceptados; vacío = cualquiera.</summary>
    public void SetColors(IEnumerable<ColorLabel> colors)
    {
        _colors.Clear();
        _colors.AddRange(colors.Distinct());
        NotifyFilterChanged();
    }

    /// <summary>Fija el lugar; null = cualquiera.</summary>
    public void SetPlace(long? placeId)
    {
        _placeId = placeId;
        NotifyFilterChanged();
    }

    /// <summary>Exige (true), prohíbe (false) o ignora (null) las caras sin nombre.</summary>
    public void SetHasUnnamedFaces(bool? value)
    {
        _hasUnnamedFaces = value;
        NotifyFilterChanged();
    }

    /// <summary>Exige (true), prohíbe (false) o ignora (null) la nota de texto.</summary>
    public void SetHasNote(bool? value)
    {
        _hasNote = value;
        NotifyFilterChanged();
    }

    /// <summary>Exige (true), prohíbe (false) o ignora (null) la grabación de audio.</summary>
    public void SetHasAudio(bool? value)
    {
        _hasAudio = value;
        NotifyFilterChanged();
    }

    /// <summary>
    /// Aplica un filtro completo de una vez, como el que pide otro módulo al saltar a Carpetas.
    /// Los chips pasan a ser la representación de ese filtro.
    /// </summary>
    public void Apply(PhotoFilter filter)
    {
        if (filter is null)
            throw new ArgumentNullException(nameof(filter));

        _folderRelPaths.Clear();
        if (filter.FolderRelPaths.Count > 0)
        {
            foreach (string path in filter.FolderRelPaths)
            {
                if (!string.IsNullOrEmpty(path))
                    _folderRelPaths.Add(path);
            }
        }
        else if (!string.IsNullOrEmpty(filter.FolderRelPath))
        {
            _folderRelPaths.Add(filter.FolderRelPath);
        }

        _includeSubfolders = filter.IncludeSubfolders;
        _rollFolders.Clear();
        _rollFolders.AddRange(filter.RollFolders);
        _rollLabel = filter.RollLabel;
        _personIds.Clear();
        _personIds.AddRange(filter.PersonIds);
        PeopleMode = filter.PeopleMode;
        _minRating = filter.MinRating;
        _picks.Clear();
        _picks.AddRange(filter.Picks);
        _colors.Clear();
        _colors.AddRange(filter.Colors);
        _yearFrom = filter.YearFrom;
        _yearTo = filter.YearTo;
        _undated = filter.Undated;
        _placeId = filter.PlaceId;
        _hasUnnamedFaces = filter.HasUnnamedFaces;
        _hasNote = filter.HasNote;
        _hasAudio = filter.HasAudio;
        _text = filter.Text;
        _similarPhotoId = null;
        _similarLabel = null;

        NotifyFilterChanged();
        OnPropertyChanged(nameof(ShowPeopleMode));
    }

    /// <summary>Guarda el filtro actual con un nombre.</summary>
    [RelayCommand]
    private void SaveFilter()
    {
        if (_services.Session is null || Filter.IsEmpty)
            return;

        string? name = _services.Dialogs.Prompt("Guardar filtro", "Nombre del filtro");
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            if (!_services.TryWithDatabase(session =>
                {
                    session.Db.Catalog.SaveFilter(name.Trim(), Filter.ToJson());
                }))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("guardar el filtro");
            return;
        }

        ReloadSavedFilters();
    }

    /// <summary>Recarga la lista de filtros guardados.</summary>
    public void ReloadSavedFilters()
    {
        if (_services.Session is null)
        {
            SavedFilters = Array.Empty<(long, string)>();
            _savedFilterJsons.Clear();
            MatchingSavedFilterId = null;
            return;
        }

        (long Id, string Name, string Json)[]? saved = _services.TryWithDatabase(session =>
            session.Db.Catalog.GetSavedFilters().ToArray());

        SavedFilters = saved?.Select(filter => (filter.Id, filter.Name)).ToArray()
            ?? Array.Empty<(long, string)>();
        _savedFilterJsons.Clear();
        if (saved is not null)
        {
            foreach ((long id, _, string json) in saved)
                _savedFilterJsons[id] = json;
        }

        UpdateMatchingSavedFilter();
        OnPropertyChanged(nameof(SavedFilters));
    }

    /// <summary>Aplica un filtro guardado por su identificador.</summary>
    public void ApplySavedFilter(long id)
    {
        if (_services.Session is null)
            return;

        string? json = _savedFilterJsons.TryGetValue(id, out string? known)
            ? known
            : _services.TryWithDatabase(session => session.Db.Catalog.GetSavedFilters()
                .FirstOrDefault(filter => filter.Id == id).Json);
        if (string.IsNullOrEmpty(json))
            return;

        try
        {
            Apply(PhotoFilter.FromJson(json));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo aplicar el filtro guardado", ex.Message);
        }
    }

    /// <summary>Borra un filtro guardado por su identificador.</summary>
    public void DeleteSavedFilter(long id)
    {
        if (_services.Session is null)
            return;

        try
        {
            if (!_services.TryWithDatabase(session => session.Db.Catalog.DeleteSavedFilter(id)))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("borrar el filtro guardado");
            return;
        }

        ReloadSavedFilters();
    }

    /// <summary>Aviso de que la operación no cabe en una colección de solo lectura.</summary>
    private void ReportReadOnly(string action)
    {
        string reason = _services.Session?.ReadOnlyReason ?? "la colección está en solo lectura";
        _services.Dialogs.ShowError($"No puedo {action}",
            $"La colección no admite cambios ahora mismo ({reason}). " +
            "Vuelve a abrirla cuando puedas escribir en ella.");
    }

    partial void OnSearchTextChanged(string value)
    {
        // En la pantalla Negativos cada pulsación va a la página, sin el retardo de sugerencias
        // (propuesta 25). Al salir de Negativos la ventana manda el texto vacío.
        if (_services.ActiveScreen == Screen.Negatives && _services.Negatives is not null)
            _services.Negatives.SendSearch(value ?? string.Empty);

        // Sin aplicación WPF (pruebas) se calcula al instante; en la ventana se espera 150 ms
        // para no consultar la base en cada pulsación (docs/DISENO.md §8.2.4).
        if (System.Windows.Application.Current is null)
        {
            RebuildSuggestions();
            return;
        }

        _searchDebounce ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _searchDebounce.Stop();
        _searchDebounce.Tick -= OnSearchDebounceTick;
        _searchDebounce.Tick += OnSearchDebounceTick;
        _searchDebounce.Start();
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounce?.Stop();
        RebuildSuggestions();
    }

    partial void OnPeopleModeChanged(PeopleMode value)
    {
        OnPropertyChanged(nameof(PeopleModeAll));
        OnPropertyChanged(nameof(PeopleModeAny));
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Recalcula las sugerencias. Con la caja vacía las ofrece al instante (personas y lugares
    /// frecuentes); al escribir, respeta el retardo de la ventana. La usa el foco de la búsqueda.
    /// </summary>
    public void RefreshSuggestions()
    {
        string text = SearchText?.Trim() ?? string.Empty;
        if (text.Length == 0 && _services.Session is not null)
        {
            ApplySuggestions(text, BuildFrequentSuggestions());
            return;
        }

        RebuildSuggestions();
    }

    private void RebuildSuggestions()
    {
        string text = SearchText?.Trim() ?? string.Empty;
        if (_services.Session is null)
        {
            ApplySuggestions(text, Array.Empty<SearchSuggestion>());
            return;
        }

        // Sin bucle de mensajes (pruebas) se calcula aquí mismo; en la ventana la consulta va
        // fuera del hilo de interfaz para no bloquear la escritura (docs/DISENO.md §8.2.4).
        if (System.Windows.Application.Current is null)
        {
            ApplySuggestions(text, BuildSuggestions(text));
            return;
        }

        int version = ++_suggestionVersion;
        BackgroundTask.Run(BuildSuggestionsAsync(text, version), _services,
            "No puedo buscar sugerencias", "Las sugerencias no se han podido calcular");
    }

    private async Task BuildSuggestionsAsync(string text, int version)
    {
        IReadOnlyList<SearchSuggestion> suggestions =
            await Task.Run(() => BuildSuggestions(text)).ConfigureAwait(true);
        if (version != _suggestionVersion)
            return;
        ApplySuggestions(text, suggestions);
    }

    private void ApplySuggestions(string text, IReadOnlyList<SearchSuggestion> suggestions)
    {
        if (!string.Equals(SearchText?.Trim() ?? string.Empty, text, StringComparison.Ordinal))
            return;
        Suggestions = suggestions;
        OnPropertyChanged(nameof(Suggestions));
        OnPropertyChanged(nameof(HasRollSuggestions));
    }

    private IReadOnlyList<SearchSuggestion> BuildSuggestions(string text)
    {
        if (text.Length == 0)
            return BuildFrequentSuggestions();

        var suggestions = new List<SearchSuggestion>();
        if (_services.Negatives is { } negatives)
        {
            suggestions.AddRange(BuildRollSuggestions(negatives, text));
            suggestions.AddRange(BuildRollFieldSuggestions(negatives, text, "film"));
            suggestions.AddRange(BuildRollFieldSuggestions(negatives, text, "camera"));
        }

        var catalogSuggestions = _services.TryWithDatabase(session =>
        {
            var found = new List<SearchSuggestion>();
            Catalog catalog = session.Db.Catalog;

            foreach (Person person in catalog.GetPeople().Where(p => Matches(p.Name, text)).Take(MaxSuggestionsPerGroup))
                found.Add(new SearchSuggestion("person", person.Name, null, person.Id));

            foreach (Folder folder in catalog.GetFolders()
                         .Where(f => f.RelPath.Length > 0 && Matches(f.Name, text))
                         .OrderBy(f => f.Name, NaturalComparer.Instance).Take(MaxSuggestionsPerGroup))
                found.Add(new SearchSuggestion("folder", folder.Name, folder.RelPath, folder.RelPath));

            foreach (Place place in catalog.GetPlaces().Where(p => Matches(p.Name, text)).Take(MaxSuggestionsPerGroup))
                found.Add(new SearchSuggestion("place", place.Name, null, place.Id));

            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int year))
                found.Add(new SearchSuggestion("year", year.ToString(CultureInfo.InvariantCulture), "Año", year));

            return found;
        }) ?? new List<SearchSuggestion>();
        suggestions.AddRange(catalogSuggestions);
        suggestions.AddRange(BuildTranscriptSuggestions(text));

        suggestions.Add(new SearchSuggestion("content", $"Buscar «{text}» en lo que sale en las fotos", null, text));
        suggestions.Add(new SearchSuggestion("text", $"Buscar «{text}» en notas y nombres", null, text));
        return suggestions;
    }

    /// <summary>
    /// Hasta cinco segmentos dichos en las notas, con el fragmento y la foto de la nota
    /// (docs/modulos/notas-pantalla.md §4). El último elemento lleva a la pantalla con el filtro.
    /// </summary>
    private IReadOnlyList<SearchSuggestion> BuildTranscriptSuggestions(string text)
    {
        var found = _services.TryWithDatabase(session =>
        {
            var items = new List<SearchSuggestion>();
            Catalog catalog = session.Db.Catalog;
            IReadOnlyList<TranscriptHit> hits = TranscriptSearch.Search(catalog, text, MaxSuggestionsPerGroup);
            foreach (TranscriptHit hit in hits)
            {
                Photo? photo = catalog.GetPhoto(hit.PhotoId);
                Recording? recording = catalog.GetRecording(hit.RecordingId);
                string secondary = photo is null
                    ? "Nota de audio"
                    : Path.GetFileName(photo.RelPath) +
                      (recording is null
                          ? string.Empty
                          : " · " + DateTimeOffset.FromUnixTimeSeconds(recording.CreatedUtc).LocalDateTime
                              .ToString(CoreAudioNotes.StampFormat, CultureInfo.InvariantCulture));
                // El fragmento conserva los corchetes de la coincidencia para pintarla en negrita;
                // el texto principal no lo repite.
                items.Add(new SearchSuggestion("transcript", "Dicho en una nota", secondary, hit,
                    Snippet: hit.Snippet));
            }

            if (items.Count > 0)
                items.Add(new SearchSuggestion("transcripts_all", "Ver todas en Notas de audio", null, text));
            return items;
        });

        return found is null ? Array.Empty<SearchSuggestion>() : found;
    }

    /// <summary>
    /// Carretes cuyo código, cámara, película, forzado, laboratorio, revelador, archivo o notas
    /// coinciden. Primero los que coinciden por código y luego por código natural.
    /// </summary>
    private IReadOnlyList<SearchSuggestion> BuildRollSuggestions(NegativesService negatives, string text)
    {
        return negatives.Snapshot.Rolls
            .Where(roll => MatchesRoll(roll, text))
            .OrderByDescending(roll => Matches(roll.Code, text))
            .ThenBy(roll => roll.Code, NaturalComparer.Instance)
            .Take(MaxSuggestionsPerGroup)
            .Select(roll => new SearchSuggestion(
                "roll",
                RollText(roll),
                "Negativos",
                roll.Id,
                RollStatusColors.For(roll.Status),
                RollSnippet(roll.Notes, text)))
            .ToArray();
    }

    private static bool MatchesRoll(RollLink roll, string text) =>
        Matches(roll.Code, text) ||
        Matches(roll.Camera, text) ||
        Matches(roll.Film, text) ||
        Matches(roll.Iso, text) ||
        Matches(roll.Lab, text) ||
        Matches(roll.Developer, text) ||
        Matches(roll.Archive, text) ||
        Matches(roll.Notes, text);

    private static string RollText(RollLink roll)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(roll.Code))
            parts.Add(roll.Code.Trim());
        if (!string.IsNullOrWhiteSpace(roll.Film))
            parts.Add(roll.Film.Trim());
        if (!string.IsNullOrWhiteSpace(roll.Status))
            parts.Add(roll.Status.Trim());
        parts.Add(roll.State == RollLinkState.NoFolder ? "sin carpeta" : $"{roll.PhotoCount} fotos");
        return string.Join(" · ", parts);
    }

    private static string? RollSnippet(string notes, string text)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return null;

        int index = Normalize(notes).IndexOf(Normalize(text), StringComparison.Ordinal);
        if (index < 0)
            return null;

        int start = Math.Max(0, index - 30);
        int length = Math.Min(notes.Length - start, text.Length + 60);
        string snippet = notes.Substring(start, length).Trim();
        return (start > 0 ? "…" : string.Empty) + snippet + (start + length < notes.Length ? "…" : string.Empty);
    }

    /// <summary>Películas o cámaras de carretes enlazados que coinciden con el texto.</summary>
    private static IReadOnlyList<SearchSuggestion> BuildRollFieldSuggestions(
        NegativesService negatives, string text, string kind)
    {
        var groups = new Dictionary<string, (string Value, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (RollLink roll in negatives.Snapshot.Rolls)
        {
            if (roll.State == RollLinkState.NoFolder || roll.FolderRelPath is null)
                continue;

            string value = (kind == "film" ? roll.Film : roll.Camera).Trim();
            if (value.Length == 0 || !Matches(value, text))
                continue;

            groups[value] = groups.TryGetValue(value, out (string Value, int Count) current)
                ? (current.Value, current.Count + 1)
                : (value, 1);
        }

        return groups.Values
            .OrderBy(item => item.Value, NaturalComparer.Instance)
            .Take(MaxSuggestionsPerGroup)
            .Select(item => new SearchSuggestion(
                kind,
                kind == "film" ? $"Película: {item.Value}" : $"Cámara: {item.Value}",
                item.Count == 1 ? "1 carrete" : $"{item.Count} carretes",
                item.Value))
            .ToArray();
    }

    /// <summary>
    /// Con la caja de búsqueda vacía ofrece las personas (8) y los lugares (5) con más fotos, para
    /// aplicar un filtro a un clic sin teclear (tarea 39 §2.4).
    /// </summary>
    private IReadOnlyList<SearchSuggestion> BuildFrequentSuggestions()
    {
        return _services.TryWithDatabase(session =>
        {
            var found = new List<SearchSuggestion>();
            foreach (PersonSummary person in new PeopleStats(session.Db).All().Take(FrequentPeopleCount))
                found.Add(new SearchSuggestion("person", person.Name, null, person.PersonId));

            var query = new PhotoQuery(session.Db);
            foreach (Place place in session.Db.Catalog.GetPlaces()
                         .Select(place => (Place: place, Count: query.Count(new PhotoFilter { PlaceId = place.Id })))
                         .OrderByDescending(item => item.Count)
                         .ThenBy(item => item.Place.Name, NaturalComparer.Instance)
                         .Take(FrequentPlacesCount)
                         .Select(item => item.Place))
                found.Add(new SearchSuggestion("place", place.Name, null, place.Id));

            return found;
        }) ?? new List<SearchSuggestion>();
    }

    /// <summary>Marca o desmarca una decisión (conmutador múltiple; O dentro del grupo).</summary>
    private void SetPick(Pick pick, bool on)
    {
        if (on)
        {
            if (_picks.Contains(pick))
                return;
            _picks.Add(pick);
        }
        else if (!_picks.Remove(pick))
        {
            return;
        }

        NotifyFilterChanged();
    }

    /// <summary>Marca o desmarca un color (conmutador múltiple; O dentro del grupo).</summary>
    private void SetColor(ColorLabel color, bool on)
    {
        if (on)
        {
            if (_colors.Contains(color))
                return;
            _colors.Add(color);
        }
        else if (!_colors.Remove(color))
        {
            return;
        }

        NotifyFilterChanged();
    }

    /// <summary>Recalcula chips y grupos activos y avisa de que cambió el filtro.</summary>
    private void NotifyFilterChanged()
    {
        RebuildChips();
        UpdateMatchingSavedFilter();
        SyncFilterProperties();
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Refresca los enlaces por valor de las celdas y de los grupos activos.</summary>
    private void SyncFilterProperties()
    {
        OnPropertyChanged(nameof(MinRating));
        OnPropertyChanged(nameof(PickRejected));
        OnPropertyChanged(nameof(PickPending));
        OnPropertyChanged(nameof(PickAccepted));
        OnPropertyChanged(nameof(ColorRed));
        OnPropertyChanged(nameof(ColorOrange));
        OnPropertyChanged(nameof(ColorYellow));
        OnPropertyChanged(nameof(ColorGreen));
        OnPropertyChanged(nameof(ColorBlue));
        OnPropertyChanged(nameof(ColorMagenta));
        OnPropertyChanged(nameof(ColorGray));
        OnPropertyChanged(nameof(ColorBlack));
        OnPropertyChanged(nameof(ColorWhite));
        OnPropertyChanged(nameof(HasUnnamedFaces));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(HasAudio));
        OnPropertyChanged(nameof(IsRatingActive));
        OnPropertyChanged(nameof(IsPickActive));
        OnPropertyChanged(nameof(IsColorActive));
        OnPropertyChanged(nameof(IsMarksActive));
        OnPropertyChanged(nameof(HasAnyFilter));
        OnPropertyChanged(nameof(MatchingSavedFilterId));
    }

    /// <summary>Identifica el filtro guardado igual al actual para marcarlo en el menú.</summary>
    private void UpdateMatchingSavedFilter()
    {
        MatchingSavedFilterId = null;
        if (_savedFilterJsons.Count == 0 || Filter.IsEmpty)
            return;

        string json = Filter.ToJson();
        foreach ((long id, string saved) in _savedFilterJsons)
        {
            if (string.Equals(saved, json, StringComparison.Ordinal))
            {
                MatchingSavedFilterId = id;
                return;
            }
        }
    }

    private void RebuildChips()
    {
        Chips.Clear();

        if (_services.Session is not null)
        {
            IReadOnlyList<FilterChip> sessionChips = _services.TryWithDatabase(session =>
            {
                var found = new List<FilterChip>();
                Catalog catalog = session.Db.Catalog;
                foreach (long personId in _personIds)
                {
                    string name = catalog.GetPerson(personId)?.Name ?? personId.ToString(CultureInfo.InvariantCulture);
                    found.Add(new FilterChip($"person:{personId}", name, "\uE716"));
                }

                if (_placeId is long placeId)
                    found.Add(new FilterChip("place", catalog.PlacePath(placeId), "\uE707"));
                return found;
            }) ?? new List<FilterChip>();

            foreach (FilterChip chip in sessionChips)
                Chips.Add(chip);
        }

        // Estrellas, escoger, color, caras sin nombre y nota ya no generan chip: su estado se ve en
        // la fila de filtros (tarea 39 §2.2).
        if (_yearFrom is not null || _yearTo is not null)
            Chips.Add(new FilterChip("years", YearText(), "\uE787"));
        if (_undated)
            Chips.Add(new FilterChip("undated", "Sin fecha", "\uE787"));
        if (_rollFolders.Count > 0)
            Chips.Add(new FilterChip("roll:", _rollLabel ?? "Carrete", "\uE8B2"));
        if (!string.IsNullOrWhiteSpace(_text))
            Chips.Add(new FilterChip("text", $"Busca «{_text}»", "\uE721"));
        if (!string.IsNullOrWhiteSpace(_contentQuery))
        {
            Chips.Add(_contentError is null
                ? new FilterChip("content", $"Contenido: «{_contentQuery}»", "\uE721")
                : new FilterChip("content", "Contenido: no disponible", "\uE783"));
        }
        if (_similarPhotoId is not null)
            Chips.Add(new FilterChip("similar", $"Parecidas a «{_similarLabel}»", "\uE8B9"));

        OnPropertyChanged(nameof(HasAnyFilter));
    }

    private string YearText()
    {
        if (_yearFrom is int from && _yearTo is int to)
            return from == to ? from.ToString(CultureInfo.InvariantCulture) : $"{from}–{to}";
        if (_yearFrom is int onlyFrom)
            return $"Desde {onlyFrom}";
        return $"Hasta {_yearTo}";
    }

    private static bool Matches(string candidate, string text) =>
        Normalize(candidate).Contains(Normalize(text), StringComparison.Ordinal);

    private static string Normalize(string value)
    {
        string decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}
