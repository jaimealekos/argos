using System.Globalization;
using System.IO;
using Argos.App.Audio;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Settings;
using Argos.App.Shell;
using Argos.Core.Audio;
using CoreAudioNotes = Argos.Core.Audio.AudioNotes;
using Argos.Core.Collections;
using Argos.Core.Export;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.AudioNotes;

/// <summary>Cómo se agrupa la lista de notas (docs/modulos/notas-pantalla.md §2).</summary>
public enum AudioNotesGrouping
{
    /// <summary>Por sesión de entrevista (de serie).</summary>
    Session,

    /// <summary>Por carpeta de la foto.</summary>
    Folder,

    /// <summary>Por fecha local de grabación.</summary>
    RecordingDate,

    /// <summary>Por persona de la foto.</summary>
    Person,

    /// <summary>Toda la lista seguida.</summary>
    None,
}

/// <summary>Orden de la lista.</summary>
public enum AudioNotesOrder
{
    /// <summary>Por fecha de grabación.</summary>
    RecordingDate,

    /// <summary>Por duración.</summary>
    Duration,

    /// <summary>Por el orden de la carpeta de la foto.</summary>
    FolderOrder,
}

/// <summary>Tipo de grupo, para los grupos especiales del final de la lista.</summary>
public enum AudioNotesGroupKind
{
    /// <summary>Grupo normal de la agrupación elegida.</summary>
    Normal,

    /// <summary>Audio de `sin-foto` sin fila.</summary>
    Orphan,

    /// <summary>Fila cuyo fichero no existe, o fichero suelto sin fila.</summary>
    MissingFile,
}

/// <summary>Una fila de la lista de notas, con los datos ya resueltos para pintarla.</summary>
public sealed partial class AudioNoteListItem : ObservableObject
{
    /// <summary>Crea la fila a partir de la nota y los nombres de sus personas.</summary>
    public AudioNoteListItem(AudioNote note, IReadOnlyList<string> persons)
    {
        Note = note ?? throw new ArgumentNullException(nameof(note));
        Persons = persons ?? Array.Empty<string>();
        Stamp = DateTimeOffset.FromUnixTimeSeconds(note.Recording.CreatedUtc).LocalDateTime
            .ToString(CoreAudioNotes.StampFormat, CultureInfo.InvariantCulture);
        Title = string.IsNullOrWhiteSpace(note.Recording.Title) ? Stamp : note.Recording.Title!;
        DurationText = AudioNoteRow.FormatDuration(TimeSpan.FromMilliseconds(note.Recording.DurationMs));
        PhotoName = Path.GetFileName(note.PhotoRelPath);
        Peaks = WaveformCache.TryGet(note.AbsolutePath);
    }

    /// <summary>Nota de Core.</summary>
    public AudioNote Note { get; }

    /// <summary>Identificador de la fila de `recordings`.</summary>
    public long RecordingId => Note.Recording.Id;

    /// <summary>Foto a la que pertenece la nota.</summary>
    public long PhotoId => Note.Recording.PhotoId;

    /// <summary>Duración en milisegundos.</summary>
    public int DurationMs => Note.Recording.DurationMs;

    /// <summary>Título o, si no lo tiene, la marca de tiempo en negrita.</summary>
    public string Title { get; }

    /// <summary>Tiene título propio.</summary>
    public bool HasCustomTitle => !string.IsNullOrWhiteSpace(Note.Recording.Title);

    /// <summary>Marca `yyyy-MM-dd HH:mm:ss`.</summary>
    public string Stamp { get; }

    /// <summary>Nombre del fichero de la foto.</summary>
    public string PhotoName { get; }

    /// <summary>Carpeta relativa de la foto.</summary>
    public string FolderRelPath => Note.FolderRelPath;

    /// <summary>Duración como «m:ss».</summary>
    public string DurationText { get; }

    /// <summary>La nota aún no se ha escuchado.</summary>
    public bool IsUnlistened => Note.Recording.ListenedUtc is null;

    /// <summary>El fichero de audio ya no existe.</summary>
    public bool IsMissingFile => !Note.FileExists;

    /// <summary>Estado guardado de la transcripción.</summary>
    public TranscriptState TranscriptState => Note.Recording.TranscriptState;

    /// <summary>Tiene texto transcrito.</summary>
    public bool HasTranscript => !string.IsNullOrWhiteSpace(Note.Recording.TranscriptText);

    /// <summary>Personas de la foto, por nombre.</summary>
    public IReadOnlyList<string> Persons { get; }

    /// <summary>«Ana · Luis · +2» para la fila, sin pasarse de tres retratos.</summary>
    public string PersonsText => Persons.Count <= 3
        ? string.Join(" · ", Persons)
        : string.Join(" · ", Persons.Take(3)) + $" +{Persons.Count - 3}";

    /// <summary>Iniciales de hasta tres personas, para los retratos de la fila.</summary>
    public IReadOnlyList<string> PersonInitials => Persons.Take(3).Select(Initials).ToArray();

    /// <summary>La transcripción falló y se puede reintentar.</summary>
    public bool IsTranscriptFailed => TranscriptState == TranscriptState.Failed;

    /// <summary>Estado de la transcripción tal como lo lee la fila.</summary>
    public string TranscriptText => TranscriptState switch
    {
        TranscriptState.Done => "Transcrita",
        TranscriptState.Failed => "Fallida",
        TranscriptState.NoSpeech => "Sin voz",
        _ => "En cola",
    };

    /// <summary>La fila está seleccionada con Ctrl o Mayús.</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>Fragmento encontrado cuando la lista se filtra por texto, o null.</summary>
    public string? Snippet { get; internal set; }

    /// <summary>Onda en memoria, si ya se calculó; null pinta una línea.</summary>
    public WaveformPeaks? Peaks { get; }

    private static string Initials(string name)
    {
        string[] parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return string.Empty;
        return parts.Length == 1
            ? char.ToUpperInvariant(parts[0][0]).ToString()
            : string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
    }
}

/// <summary>Un grupo de la lista: sesión, carpeta, fecha, persona o uno de los especiales.</summary>
public sealed partial class AudioNotesGroup : ObservableObject
{
    /// <summary>Crea un grupo normal.</summary>
    public AudioNotesGroup(string header, string detail, IReadOnlyList<AudioNoteListItem> rows,
        AudioNotesGroupKind kind = AudioNotesGroupKind.Normal)
    {
        Header = header;
        Detail = detail;
        Rows = rows;
        Kind = kind;
    }

    /// <summary>Título visible del grupo.</summary>
    public string Header { get; }

    /// <summary>«14 fotos · 32 min».</summary>
    public string Detail { get; }

    /// <summary>Filas del grupo.</summary>
    public IReadOnlyList<AudioNoteListItem> Rows { get; }

    /// <summary>Tipo del grupo.</summary>
    public AudioNotesGroupKind Kind { get; }

    /// <summary>Es uno de los grupos especiales del final.</summary>
    public bool IsSpecial => Kind != AudioNotesGroupKind.Normal;

    /// <summary>Ficheros sueltos del grupo de revisión, para «Asignar a una foto».</summary>
    public IReadOnlyList<OrphanAudioFile> Orphans { get; init; } = Array.Empty<OrphanAudioFile>();

    /// <summary>Está desplegado; la cabecera del grupo lo pliega.</summary>
    [ObservableProperty]
    private bool isExpanded = true;
}

/// <summary>
/// Pantalla Notas de audio (docs/modulos/notas-pantalla.md): agrupa, filtra, ordena y resume las
/// notas de la colección; reproduce una nota o un relato y busca en lo transcrito.
/// </summary>
public sealed partial class AudioNotesViewModel : ObservableObject, IDisposable, INavigationStateSource
{
    /// <summary>Por debajo de esta duración la nota es «muy corta» (3 s).</summary>
    public const int ShortNoteMilliseconds = 3_000;

    /// <summary>Por encima de esta duración la nota es «larga» (2 min).</summary>
    public const int LongNoteMilliseconds = 120_000;

    /// <summary>Tope de coincidencias de transcripción que se leen para la lista.</summary>
    private const int MaxTranscriptHits = 500;

    private readonly AppServices _services;
    private readonly AudioPlayback _playback;
    private readonly AudioStripViewModel _audio;
    private readonly TranscriptionQueue? _transcription;
    private readonly Dictionary<long, AudioNoteListItem> _allItems = new();
    private readonly List<AudioNoteListItem> _selection = new();
    private AudioNote[] _all = Array.Empty<AudioNote>();
    private OrphanAudioFile[] _orphans = Array.Empty<OrphanAudioFile>();
    private Dictionary<long, string[]> _personsByPhoto = new();
    private Dictionary<long, TranscriptHit> _hits = new();
    private string? _personFilterName;
    private AudioNote[] _story = Array.Empty<AudioNote>();
    private int _storyIndex;
    private AudioNoteListItem? _selectionAnchor;
    private long? _selectionId;
    private bool _suppressOpenOnSelection;
    private int _reloadVersion;
    private CancellationTokenSource? _exportCts;
    private bool _disposed;

    /// <summary>Crea la pantalla sobre el estado compartido y el reproductor único.</summary>
    public AudioNotesViewModel(AppServices services, AudioPlayback? playback = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _playback = playback ?? services.Playback;
        _audio = new AudioStripViewModel(services, _playback);
        _playback.Ended += OnPlaybackEnded;
        _transcription = services.Transcription;
        if (_transcription is not null)
        {
            _transcription.RecordingTranscribed += OnRecordingTranscribed;
            _transcription.ProgressChanged += OnTranscriptionProgress;
        }
        if (services.AudioNotes is { } notes)
            notes.Changed += OnAudioNotesChanged;
        Whisper = new WhisperModelViewModel(services.WhisperModel, services.Dispatcher);
        Whisper.PropertyChanged += OnWhisperPropertyChanged;
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
    }

    /// <summary>Despachador de la interfaz; null en pruebas sin WPF. Inyectable.</summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>Se dispara al cambiar la selección o los filtros que merecen un paso de historial.</summary>
    public event EventHandler? NavigationChanged;

    /// <summary>Reproductor compartido de la derecha.</summary>
    public AudioStripViewModel Audio => _audio;

    /// <summary>Cargador de miniaturas de la colección, o null sin sesión.</summary>
    public ThumbnailLoader? Thumbs => _services.Session is null ? null : _services.Thumbs;

    /// <summary>Estado y descarga del modelo de voz, para el aviso de la pantalla.</summary>
    public WhisperModelViewModel Whisper { get; }

    /// <summary>Hay notas pendientes y falta el modelo: arriba se ofrece descargarlo.</summary>
    public bool ShowMissingModelNotice =>
        _services.Transcription?.Current is { ModelMissing: true } &&
        _all.Any(note => note.Recording.TranscriptState == TranscriptState.Pending);

    /// <summary>Texto del aviso: el error de descarga si lo hay; si no, la explicación de la falta.</summary>
    public string MissingModelText => Whisper.Status.State == WhisperModelState.Failed
        ? Whisper.StatusText
        : WhisperModelText.MissingModelNotice;

    /// <summary>La colección abierta no admite escrituras.</summary>
    public bool IsReadOnly => _services.Session is null || _services.Session.ReadOnly;

    /// <summary>Se pueden borrar, mover o marcar notas.</summary>
    public bool CanWrite => !IsReadOnly;

    /// <summary>Filas que pasan los filtros, ya ordenadas.</summary>
    [ObservableProperty]
    private IReadOnlyList<AudioNoteListItem> notes = Array.Empty<AudioNoteListItem>();

    /// <summary>Grupos de la lista filtrada, con los especiales al final.</summary>
    [ObservableProperty]
    private IReadOnlyList<AudioNotesGroup> groups = Array.Empty<AudioNotesGroup>();

    /// <summary>Nota abierta en el reproductor.</summary>
    [ObservableProperty]
    private AudioNoteListItem? selectedRow;

    /// <summary>Filas seleccionadas con Ctrl o Mayús para las acciones en lote.</summary>
    public IReadOnlyList<AudioNoteListItem> Selection => _selection;

    /// <summary>Cuántas filas hay seleccionadas.</summary>
    public int SelectionCount => _selection.Count;

    /// <summary>Hay más de una fila seleccionada: se enseñan las acciones en lote.</summary>
    public bool HasMultipleSelection => _selection.Count > 1;

    /// <summary>Hay una exportación en curso y se puede cancelar.</summary>
    [ObservableProperty]
    private bool isExporting;

    /// <summary>Agrupación actual; de serie, por sesión.</summary>
    [ObservableProperty]
    private AudioNotesGrouping groupBy = AudioNotesGrouping.Session;

    /// <summary>Orden actual; de serie, por fecha de grabación.</summary>
    [ObservableProperty]
    private AudioNotesOrder orderBy = AudioNotesOrder.RecordingDate;

    /// <summary>Solo las que no se han escuchado.</summary>
    [ObservableProperty]
    private bool onlyUnlistened;

    /// <summary>Solo las de menos de <see cref="ShortNoteMilliseconds"/>.</summary>
    [ObservableProperty]
    private bool onlyShort;

    /// <summary>Solo las de más de <see cref="LongNoteMilliseconds"/>.</summary>
    [ObservableProperty]
    private bool onlyLong;

    /// <summary>Solo las que tienen título.</summary>
    [ObservableProperty]
    private bool onlyTitled;

    /// <summary>Solo las que tienen texto transcrito.</summary>
    [ObservableProperty]
    private bool onlyWithText;

    /// <summary>Solo las pendientes de transcribir.</summary>
    [ObservableProperty]
    private bool onlyPending;

    /// <summary>Carpeta de la foto por la que filtrar, o null.</summary>
    [ObservableProperty]
    private string? folderFilter;

    /// <summary>Persona de la foto por la que filtrar, o null.</summary>
    [ObservableProperty]
    private long? personFilter;

    /// <summary>Fecha local mínima de grabación, o null.</summary>
    [ObservableProperty]
    private DateTime? dateFrom;

    /// <summary>Fecha local máxima de grabación, o null.</summary>
    [ObservableProperty]
    private DateTime? dateTo;

    /// <summary>Texto de la caja de búsqueda: nombre, carpeta, título, persona o transcripción.</summary>
    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>Se está reproduciendo un relato (una nota tras otra cambiando la foto).</summary>
    [ObservableProperty]
    private bool isStory;

    /// <summary>Carpetas de las fotos con notas, para el filtro de carpeta.</summary>
    public IReadOnlyList<string> Folders { get; private set; } = Array.Empty<string>();

    /// <summary>Carpeta elegida en el filtro, o null.</summary>
    public string? SelectedFolder
    {
        get => FolderFilter;
        set => FolderFilter = value;
    }

    /// <summary>Personas de las fotos con notas, para el filtro de persona.</summary>
    public IReadOnlyList<AudioNotesPerson> People { get; private set; } = Array.Empty<AudioNotesPerson>();

    /// <summary>Persona elegida en el filtro, o null.</summary>
    public AudioNotesPerson? SelectedPerson
    {
        get => PersonFilter is long id ? People.FirstOrDefault(person => person.Id == id) : null;
        set => PersonFilter = value?.Id;
    }

    /// <summary>Resumen de la colección entera, no del filtro: «50 notas · 53 min · …».</summary>
    public string SummaryText
    {
        get
        {
            int sessions = _all.Select(note => note.DerivedSessionId).Distinct().Count();
            int unlistened = _all.Count(note => note.Recording.ListenedUtc is null);
            int pending = _all.Count(note => note.Recording.TranscriptState == TranscriptState.Pending);
            TimeSpan total = TimeSpan.FromMilliseconds(_all.Sum(note => (long)note.Recording.DurationMs));
            int photos = _all.Select(note => note.Recording.PhotoId).Distinct().Count();
            return $"{Count(_all.Length, "nota", "notas")} · {FormatTotal(total)} · " +
                $"{Count(photos, "foto", "fotos")} · {Count(sessions, "sesión", "sesiones")} · " +
                $"{unlistened} sin escuchar · {pending} por transcribir";
        }
    }

    /// <summary>Nombres de las agrupaciones, en el orden del desplegable.</summary>
    public IReadOnlyList<string> GroupingNames { get; } = new[]
    {
        "Sesión", "Carpeta", "Fecha de grabación", "Persona", "Sin agrupar",
    };

    /// <summary>Nombres de los órdenes, en el orden del desplegable.</summary>
    public IReadOnlyList<string> OrderNames { get; } = new[]
    {
        "Fecha de grabación", "Duración", "Orden de la carpeta",
    };

    /// <summary>Índice del desplegable de agrupación.</summary>
    public int GroupingIndex
    {
        get => (int)GroupBy;
        set => GroupBy = (AudioNotesGrouping)Math.Clamp(value, 0, GroupingNames.Count - 1);
    }

    /// <summary>Índice del desplegable de orden.</summary>
    public int OrderIndex
    {
        get => (int)OrderBy;
        set => OrderBy = (AudioNotesOrder)Math.Clamp(value, 0, OrderNames.Count - 1);
    }

    /// <summary>Lee la colección fuera del hilo de interfaz y reconstruye la lista.</summary>
    public async Task ReloadAsync()
    {
        int version = ++_reloadVersion;
        CoreAudioNotes? notes = _services.AudioNotes;
        if (notes is null)
        {
            _all = Array.Empty<AudioNote>();
            _orphans = Array.Empty<OrphanAudioFile>();
            _personsByPhoto = new Dictionary<long, string[]>();
            _hits = new Dictionary<long, TranscriptHit>();
            Rebuild();
            return;
        }

        string text = SearchText?.Trim() ?? string.Empty;
        ReloadData data = await BackgroundTask.OffUiAsync(Dispatcher, () => Read(notes, text)).ConfigureAwait(true);
        if (version != _reloadVersion)
            return;
        _all = data.Notes;
        _orphans = data.Orphans;
        _personsByPhoto = data.Persons;
        _hits = data.Hits;
        Folders = data.Notes.Select(note => note.FolderRelPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase).ToArray();
        People = data.People;
        _personFilterName = PersonFilter is long personId
            ? data.People.FirstOrDefault(person => person.Id == personId)?.Name
            : null;
        OnPropertyChanged(nameof(Folders));
        OnPropertyChanged(nameof(People));
        OnPropertyChanged(nameof(SelectedPerson));
        Rebuild();
    }

    /// <summary>Aplica una petición de navegación: filtro por texto o nota abierta en un segmento.</summary>
    public async Task ApplyNavigationAsync(AudioNotesNavigation request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.IsNullOrWhiteSpace(request.Text))
            SearchText = request.Text;
        if (request.PendingOnly)
            OnlyPending = true;

        await ReloadAsync().ConfigureAwait(true);
        if (request.RecordingId is not long id)
            return;

        AudioNoteListItem? row = _allItems.TryGetValue(id, out AudioNoteListItem? found) ? found : null;
        if (row is null)
            return;

        SelectRowSilently(row);
        await _audio.OpenPhoto(row.PhotoId, playFirst: true, seekSegmentRecordingId: id, seekMs: request.StartMs)
            .ConfigureAwait(true);
    }

    /// <summary>Reproduce las filas indicadas (o la lista filtrada) seguidas, cambiando la foto.</summary>
    public void PlayStory(IReadOnlyList<AudioNoteListItem>? rows = null)
    {
        // Las notas vacías no suenan ni terminan: el relato se quedaría parado en ellas (tarea 130).
        AudioNote[] story = (rows ?? Notes).Select(row => row.Note)
            .Where(note => note.Recording.DurationMs > 0).ToArray();
        if (story.Length == 0)
            return;

        _story = story;
        _storyIndex = 0;
        IsStory = true;
        BackgroundTask.Run(PlayStoryAtAsync(0), _services,
            "No puedo reproducir el relato", "El relato no se ha podido iniciar");
    }

    /// <summary>Para el relato; la nota cargada se queda en el reproductor.</summary>
    public void StopStory()
    {
        IsStory = false;
        _story = Array.Empty<AudioNote>();
        _storyIndex = 0;
        _playback.Queue = Array.Empty<AudioNote>();
        _playback.Stop();
    }

    /// <summary>Reproduce una fila concreta desde el principio.</summary>
    public void PlayRow(AudioNoteListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        SelectRowSilently(row);
        BackgroundTask.Run(_audio.OpenPhoto(row.PhotoId, playFirst: true, seekSegmentRecordingId: row.RecordingId),
            _services, "No puedo reproducir la nota", "La nota no se ha podido reproducir");
    }

    /// <summary>Quita los filtros sin tocar la agrupación ni el orden.</summary>
    public void ClearFilters()
    {
        OnlyUnlistened = false;
        OnlyShort = false;
        OnlyLong = false;
        OnlyTitled = false;
        OnlyWithText = false;
        OnlyPending = false;
        FolderFilter = null;
        PersonFilter = null;
        DateFrom = null;
        DateTo = null;
        SearchText = string.Empty;
    }

    /// <summary>Asigna un audio de `sin-foto` a una foto.</summary>
    public async Task AssignOrphanAsync(OrphanAudioFile orphan, long photoId)
    {
        ArgumentNullException.ThrowIfNull(orphan);
        try
        {
            await WriteAsync(() => _services.AudioNotes?.AssignOrphan(orphan.AbsolutePath, photoId))
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo asignar el audio", ex.Message);
        }
    }

    /// <summary>Reproduce un audio sin fila con el reproductor único.</summary>
    public void PlayOrphan(OrphanAudioFile orphan)
    {
        ArgumentNullException.ThrowIfNull(orphan);
        string fileName = _services.Session is { } session
            ? Path.GetRelativePath(session.AudioDir, orphan.AbsolutePath)
            : Path.GetFileName(orphan.AbsolutePath);
        var recording = new Recording(0, 0, fileName,
            (int)Math.Round(orphan.Duration.TotalMilliseconds),
            new DateTimeOffset(orphan.StartedLocal).ToUnixTimeSeconds());
        var note = new AudioNote(recording, orphan.AbsolutePath, string.Empty, string.Empty, 0,
            File.Exists(orphan.AbsolutePath));
        _playback.Open(note, play: true);
    }

    /// <summary>
    /// Borra un audio sin fila con la confirmación escrita; queda en la papelera y no se deshace.
    /// </summary>
    public async Task DeleteOrphanAsync(OrphanAudioFile orphan)
    {
        ArgumentNullException.ThrowIfNull(orphan);
        if (IsReadOnly)
            return;

        string name = Path.GetFileName(orphan.AbsolutePath);
        if (!DeleteConfirmation.Confirm(_services.Dialogs, name, 1))
            return;

        if (_playback.Current is { } current &&
            string.Equals(Path.GetFullPath(current.AbsolutePath), Path.GetFullPath(orphan.AbsolutePath),
                StringComparison.OrdinalIgnoreCase))
        {
            _playback.Stop();
        }

        try
        {
            await WriteAsync(() => _services.AudioNotes?.DeleteOrphan(orphan.AbsolutePath)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo borrar el audio", ex.Message);
            return;
        }

        _services.Dialogs.Toast("Audio movido a la papelera.");
    }

    /// <summary>Quita de la lista una nota cuyo fichero ya no existe.</summary>
    public async Task ForgetMissingAsync(AudioNoteListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            await WriteAsync(() => _services.AudioNotes?.ForgetMissing(row.RecordingId)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo quitar la nota de la lista", ex.Message);
        }
    }

    /// <summary>
    /// Aplica un clic en una fila: sin modificador selecciona solo esa; con Ctrl añade o quita; con
    /// Mayús toma el rango desde la última fila elegida.
    /// </summary>
    public void SelectRow(AudioNoteListItem row, bool ctrl, bool shift)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (shift && _selectionAnchor is { } anchor)
        {
            int from = IndexOf(anchor);
            int to = IndexOf(row);
            if (from >= 0 && to >= 0)
            {
                _selection.Clear();
                for (int index = Math.Min(from, to); index <= Math.Max(from, to); index++)
                    _selection.Add(Notes[index]);
                SelectedRow = row;
                RaiseSelectionChanged();
                return;
            }
        }

        if (ctrl)
        {
            if (_selection.Remove(row))
            {
                if (ReferenceEquals(SelectedRow, row))
                    SelectedRow = _selection.Count > 0 ? _selection[^1] : null;
                _selectionAnchor = _selection.Count > 0 ? _selection[^1] : null;
            }
            else
            {
                _selection.Add(row);
                SelectedRow = row;
                _selectionAnchor = row;
            }

            RaiseSelectionChanged();
            return;
        }

        _selection.Clear();
        _selection.Add(row);
        _selectionAnchor = row;
        SelectedRow = row;
        RaiseSelectionChanged();
    }

    /// <summary>
    /// Cambia la nota abierta sin que la selección mande abrir el reproductor: lo usan el relato,
    /// el doble clic y la navegación «Dicho en notas», que ya cargan y reproducen su nota.
    /// </summary>
    private void SelectRowSilently(AudioNoteListItem? row)
    {
        _selection.Clear();
        if (row is not null)
        {
            _selection.Add(row);
            _selectionAnchor = row;
        }
        else
        {
            _selectionAnchor = null;
        }

        if (!ReferenceEquals(SelectedRow, row))
        {
            _suppressOpenOnSelection = true;
            try
            {
                SelectedRow = row;
            }
            finally
            {
                _suppressOpenOnSelection = false;
            }
        }

        RaiseSelectionChanged();
    }

    /// <summary>
    /// Clic derecho en una fila: si ya está en la selección, la selección se conserva para que el
    /// menú actúe sobre todas; si no, pasa a ser la única seleccionada (tarea 162).
    /// </summary>
    public void SelectForContextMenu(AudioNoteListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!_selection.Contains(row))
            SelectRow(row, ctrl: false, shift: false);
    }

    /// <summary>Vacía la selección múltiple.</summary>
    public void ClearSelection()
    {
        _selection.Clear();
        _selectionAnchor = null;
        RaiseSelectionChanged();
    }

    /// <summary>Filas sobre las que actúan los botones: la selección o, si no hay, la abierta.</summary>
    public IReadOnlyList<AudioNoteListItem> RowsForAction()
    {
        if (_selection.Count > 0)
            return _selection.ToArray();
        return SelectedRow is { } row ? new[] { row } : Array.Empty<AudioNoteListItem>();
    }

    /// <summary>Borra la nota seleccionada o todas las seleccionadas, con confirmación y deshacer.</summary>
    public async Task DeleteSelectedAsync()
    {
        IReadOnlyList<AudioNoteListItem> rows = RowsForAction();
        if (rows.Count == 0 || IsReadOnly)
            return;

        string? title = rows.Count == 1 ? rows[0].Title : null;
        if (!DeleteConfirmation.Confirm(_services.Dialogs, title, rows.Count))
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        try
        {
            await WriteAsync(() =>
            {
                if (ids.Length == 1)
                    _services.AudioNotes?.Delete(ids[0]);
                else
                    _services.AudioNotes?.DeleteMany(ids);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo borrar la nota", ex.Message);
            return;
        }

        _services.Dialogs.Toast(ids.Length == 1 ? "Nota borrada." : $"{ids.Length} notas borradas.",
            "Deshacer", () => _services.TryWithDatabase(session => session.Db.Undo.Undo()));
        ClearSelection();
    }

    /// <summary>Marca como escuchadas las filas indicadas.</summary>
    public async Task MarkListenedAsync(IEnumerable<AudioNoteListItem> rows)
    {
        AudioNoteListItem[] snapshot = rows.ToArray();
        try
        {
            await WriteAsync(() =>
            {
                foreach (AudioNoteListItem row in snapshot)
                    _services.AudioNotes?.MarkListened(row.RecordingId);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo marcar la nota", ex.Message);
        }
    }

    /// <summary>Mueve la nota abierta o todas las seleccionadas a la misma foto.</summary>
    public async Task MoveSelectedToAsync(long photoId)
    {
        AudioNoteListItem[] snapshot = RowsForAction().ToArray();
        try
        {
            await WriteAsync(() =>
            {
                foreach (AudioNoteListItem row in snapshot)
                    _services.AudioNotes?.MoveToPhoto(row.RecordingId, photoId);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo mover la nota", ex.Message);
        }
    }

    /// <summary>Vuelve a encolar la transcripción de una nota fallida.</summary>
    public void RetryTranscription(AudioNoteListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _services.Transcription?.Retry(row.RecordingId);
    }

    /// <summary>Abre la foto de la nota en Carpetas con el reproductor abierto.</summary>
    public void OpenInBrowser(AudioNoteListItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _services.Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new Argos.Core.Queries.PhotoFilter { FolderRelPath = row.FolderRelPath, IncludeSubfolders = false },
            SelectPhotoId = row.PhotoId,
            OpenPreview = true,
        });
    }

    /// <summary>
    /// Exporta un grupo con sus MP3, una foto por nota e «indice.csv», en segundo plano y sin tocar
    /// la colección (docs/modulos/notas-pantalla.md §3).
    /// </summary>
    public Task ExportGroupAsync(AudioNotesGroup group, string targetDir, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(group);
        return ExportRowsAsync(group.Rows, group.Header, targetDir, cancellationToken);
    }

    /// <summary>Exporta la selección múltiple como un solo grupo.</summary>
    public Task ExportSelectionAsync(IReadOnlyList<AudioNoteListItem> rows, string targetDir,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return ExportRowsAsync(rows, "Notas de audio", targetDir, cancellationToken);
    }

    /// <summary>Cancela la exportación en curso, si la hay.</summary>
    public void CancelExport() => _exportCts?.Cancel();

    private async Task ExportRowsAsync(IReadOnlyList<AudioNoteListItem> rows, string groupName,
        string targetDir, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDir);
        CoreAudioNotes? notes = _services.AudioNotes;
        if (notes is null || rows.Count == 0 || IsExporting)
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _exportCts = linked;
        IsExporting = true;
        var progress = new Progress<double>(value =>
            _services.SetScreenStatus($"Exportando notas · {(int)Math.Round(value * 100)} %"));
        try
        {
            string directory = await Task.Run(() => notes.ExportGroup(ids, targetDir, groupName,
                ExportPhotoJpeg, progress, linked.Token), linked.Token).ConfigureAwait(true);
            _services.Dialogs.Toast($"Grupo exportado a «{directory}».");
        }
        catch (OperationCanceledException)
        {
            _services.Dialogs.Toast("Exportación cancelada.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo exportar el grupo", ex.Message);
        }
        finally
        {
            _exportCts = null;
            IsExporting = false;
            _services.SetScreenStatus(null);
        }
    }

    [RelayCommand]
    private async Task ReloadCommandAsync() => await ReloadAsync().ConfigureAwait(true);

    [RelayCommand]
    private void PlayStoryCommand() => PlayStory();

    [RelayCommand]
    private void PlayStoryGroupCommand(AudioNotesGroup? group)
    {
        if (group is not null)
            PlayStory(group.Rows);
    }

    [RelayCommand]
    private void StopStoryCommand() => StopStory();

    [RelayCommand]
    private async Task DeleteSelectedRowsAsync() => await DeleteSelectedAsync().ConfigureAwait(true);

    [RelayCommand]
    private async Task MarkSelectedListenedAsync() =>
        await MarkListenedAsync(RowsForAction()).ConfigureAwait(true);

    [RelayCommand]
    private void CancelExportCommand() => CancelExport();

    [RelayCommand]
    private void PlayRowCommand(AudioNoteListItem? row)
    {
        if (row is not null)
            PlayRow(row);
    }

    [RelayCommand]
    private void ClearFiltersCommand() => ClearFilters();

    private ReloadData Read(CoreAudioNotes notes, string text)
    {
        AudioNote[] all = notes.All().ToArray();
        OrphanAudioFile[] orphans = notes.Orphans().ToArray();
        var persons = new Dictionary<long, string[]>();
        var hits = new Dictionary<long, TranscriptHit>();
        AudioNotesPerson[] people = Array.Empty<AudioNotesPerson>();

        long[] photoIds = all.Select(note => note.Recording.PhotoId).Distinct().ToArray();
        _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            Person[] peopleRows = catalog.GetPeople().OrderBy(person => person.Name, StringComparer.CurrentCulture).ToArray();
            people = peopleRows.Select(person => new AudioNotesPerson(person.Id, person.Name)).ToArray();
            Dictionary<long, string> names = peopleRows.ToDictionary(person => person.Id, person => person.Name);
            var grouped = new Dictionary<long, List<string>>();
            foreach (Face face in catalog.GetFaces(new FaceQuery { PhotoIds = photoIds }))
            {
                if (face.PersonId is not long personId || !names.TryGetValue(personId, out string? name))
                    continue;
                if (!grouped.TryGetValue(face.PhotoId, out List<string>? list))
                    grouped[face.PhotoId] = list = new List<string>();
                if (!list.Contains(name, StringComparer.Ordinal))
                    list.Add(name);
            }

            foreach ((long photoId, List<string> list) in grouped)
                persons[photoId] = list.OrderBy(name => name, StringComparer.CurrentCulture).ToArray();

            if (text.Length > 0)
            {
                foreach (TranscriptHit hit in TranscriptSearch.Search(catalog, text, MaxTranscriptHits))
                    hits.TryAdd(hit.RecordingId, hit);
            }
        });

        return new ReloadData(all, orphans, persons, hits, people);
    }

    private void Rebuild()
    {
        var filtered = new List<AudioNoteListItem>(_all.Length);
        _allItems.Clear();
        foreach (AudioNote note in _all)
        {
            IReadOnlyList<string> persons = _personsByPhoto.TryGetValue(note.Recording.PhotoId, out string[]? names)
                ? names
                : Array.Empty<string>();
            var item = new AudioNoteListItem(note, persons);
            _allItems[item.RecordingId] = item;
            string? snippet = SnippetFor(item);
            item.Snippet = snippet;
            if (Matches(item, snippet))
                filtered.Add(item);
        }

        IEnumerable<AudioNoteListItem> ordered = OrderBy switch
        {
            AudioNotesOrder.Duration => filtered.OrderBy(item => item.DurationMs).ThenBy(item => item.RecordingId),
            AudioNotesOrder.FolderOrder => filtered
                .OrderBy(item => item.Note.PhotoRelPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Note.Recording.CreatedUtc)
                .ThenBy(item => item.RecordingId),
            _ => filtered.OrderBy(item => item.Note.Recording.CreatedUtc).ThenBy(item => item.RecordingId),
        };
        AudioNoteListItem[] rows = ordered.ToArray();
        Notes = rows;
        Groups = BuildGroups(rows);
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ShowMissingModelNotice));

        // La selección múltiple sobrevive a los filtros solo con las filas que siguen visibles.
        HashSet<long> selectedIds = _selection.Select(row => row.RecordingId).ToHashSet();
        _selection.Clear();
        foreach (AudioNoteListItem row in rows)
        {
            if (selectedIds.Contains(row.RecordingId))
                _selection.Add(row);
        }

        _selectionAnchor = _selection.Count > 0 ? _selection[^1] : null;
        RaiseSelectionChanged();

        if (_selectionId is long id && _allItems.TryGetValue(id, out AudioNoteListItem? selected))
            SelectedRow = selected;
        else if (SelectedRow is not null && !_allItems.ContainsKey(SelectedRow.RecordingId))
            SelectedRow = null;
    }

    private string? SnippetFor(AudioNoteListItem item)
    {
        string text = SearchText?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return null;

        if (_hits.TryGetValue(item.RecordingId, out TranscriptHit? hit) && hit is not null)
            return hit.Snippet;

        if (Contains(item.Title, text))
            return item.Title;
        if (Contains(item.PhotoName, text))
            return item.PhotoName;
        if (Contains(item.FolderRelPath, text))
            return item.FolderRelPath;
        return item.Persons.FirstOrDefault(name => Contains(name, text));
    }

    private bool Matches(AudioNoteListItem item, string? snippet)
    {
        if (OnlyUnlistened && !item.IsUnlistened)
            return false;
        if (OnlyShort && item.DurationMs >= ShortNoteMilliseconds)
            return false;
        if (OnlyLong && item.DurationMs <= LongNoteMilliseconds)
            return false;
        if (OnlyTitled && !item.HasCustomTitle)
            return false;
        if (OnlyWithText && !item.HasTranscript)
            return false;
        if (OnlyPending && item.TranscriptState != TranscriptState.Pending)
            return false;
        if (FolderFilter is { Length: > 0 } folder &&
            !string.Equals(item.FolderRelPath, folder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (PersonFilter is not null &&
            (_personFilterName is null ||
             !_personsByPhoto.TryGetValue(item.PhotoId, out string[]? persons) ||
             !persons.Contains(_personFilterName, StringComparer.Ordinal)))
        {
            return false;
        }

        if (DateFrom is DateTime from && LocalDate(item) < from.Date)
            return false;
        if (DateTo is DateTime to && LocalDate(item) > to.Date)
            return false;

        string text = SearchText?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return true;

        return snippet is not null;
    }

    private IReadOnlyList<AudioNotesGroup> BuildGroups(IReadOnlyList<AudioNoteListItem> rows)
    {
        var groups = new List<AudioNotesGroup>();
        switch (GroupBy)
        {
            case AudioNotesGrouping.None:
                groups.Add(Group("Todas las notas", rows));
                break;
            case AudioNotesGrouping.Folder:
                foreach (IGrouping<string, AudioNoteListItem> group in rows
                             .GroupBy(item => item.FolderRelPath, StringComparer.OrdinalIgnoreCase)
                             .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                {
                    groups.Add(Group(string.IsNullOrEmpty(group.Key) ? "Sin carpeta" : group.Key, group.ToArray()));
                }
                break;
            case AudioNotesGrouping.RecordingDate:
                foreach (IGrouping<DateTime, AudioNoteListItem> group in rows
                             .GroupBy(LocalDate)
                             .OrderBy(group => group.Key))
                {
                    groups.Add(Group(group.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), group.ToArray()));
                }
                break;
            case AudioNotesGrouping.Person:
                foreach (IGrouping<string, AudioNoteListItem> group in rows
                             .GroupBy(item => item.Persons.FirstOrDefault() ?? "Sin persona")
                             .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    groups.Add(Group(group.Key, group.ToArray()));
                }
                break;
            default:
                foreach (IGrouping<long, AudioNoteListItem> group in rows
                             .GroupBy(item => item.Note.DerivedSessionId)
                             .OrderBy(group => group.Key))
                {
                    DateTime start = DateTimeOffset.FromUnixTimeSeconds(group.Key).LocalDateTime;
                    groups.Add(Group($"Sesión del {start:yyyy-MM-dd HH:mm}", group.ToArray()));
                }
                break;
        }

        var missingRows = rows.Where(item => item.IsMissingFile).ToArray();
        OrphanAudioFile[] looseFiles = _orphans.Where(orphan => !orphan.InSinFoto).ToArray();
        if (missingRows.Length > 0 || looseFiles.Length > 0)
        {
            groups.Add(new AudioNotesGroup("Revisión de ficheros", string.Empty, missingRows,
                AudioNotesGroupKind.MissingFile)
            {
                Orphans = looseFiles,
            });
        }

        OrphanAudioFile[] orphans = _orphans.Where(orphan => orphan.InSinFoto).ToArray();
        if (orphans.Length > 0)
        {
            groups.Add(new AudioNotesGroup("Sin foto asignada", string.Empty,
                Array.Empty<AudioNoteListItem>(), AudioNotesGroupKind.Orphan)
            {
                Orphans = orphans,
            });
        }

        return groups;
    }

    private static AudioNotesGroup Group(string header, IReadOnlyList<AudioNoteListItem> rows)
    {
        TimeSpan total = TimeSpan.FromMilliseconds(rows.Sum(row => (long)row.DurationMs));
        int photos = rows.Select(row => row.PhotoId).Distinct().Count();
        return new AudioNotesGroup(header, $"{FormatTotal(total)} · {Count(photos, "foto", "fotos")}", rows);
    }

    private async Task PlayStoryAtAsync(int index)
    {
        if (index >= _story.Length)
        {
            StopStory();
            return;
        }

        _storyIndex = index;
        AudioNote note = _story[index];
        if (_allItems.TryGetValue(note.Recording.Id, out AudioNoteListItem? row))
            SelectRowSilently(row);

        // La selección no abre el reproductor: el relato carga y arranca la nota una sola vez.
        await _audio.OpenPhoto(note.Recording.PhotoId, playFirst: true,
            seekSegmentRecordingId: note.Recording.Id).ConfigureAwait(true);
        _playback.Queue = Array.Empty<AudioNote>();
    }

    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        if (!IsStory)
            return;
        _services.Post(() =>
        {
            if (IsStory)
            {
                BackgroundTask.Run(PlayStoryAtAsync(_storyIndex + 1), _services,
                    "No puedo seguir el relato", "El relato se ha detenido");
            }
        });
    }

    private void OnAudioNotesChanged(object? sender, AudioNotesChangedEventArgs e)
    {
        if (_disposed)
            return;
        _services.Post(() => BackgroundTask.Run(ReloadAsync(), _services,
            "No puedo actualizar las notas", "La lista de notas no se ha podido actualizar"));
    }

    /// <summary>
    /// Al terminar una nota, la fila y el reproductor se refrescan solos
    /// (docs/modulos/notas-pantalla.md §5).
    /// </summary>
    private void OnRecordingTranscribed(object? sender, long recordingId)
    {
        if (_disposed)
            return;
        _services.Post(() =>
        {
            if (!_disposed)
            {
                BackgroundTask.Run(ReloadAsync(), _services,
                    "No puedo actualizar las notas", "La lista de notas no se ha podido actualizar");
            }
        });
    }

    /// <summary>El modelo puede aparecer o desaparecer mientras la pantalla está abierta.</summary>
    private void OnTranscriptionProgress(object? sender, TranscriptionProgress progress)
    {
        if (_disposed)
            return;
        _services.Post(() =>
        {
            if (!_disposed)
                OnPropertyChanged(nameof(ShowMissingModelNotice));
        });
    }

    /// <summary>El aviso usa el texto del fallo mientras la descarga está en error.</summary>
    private void OnWhisperPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_disposed && e.PropertyName == nameof(WhisperModelViewModel.StatusText))
            OnPropertyChanged(nameof(MissingModelText));
    }

    private static DateTime LocalDate(AudioNoteListItem item) =>
        DateTimeOffset.FromUnixTimeSeconds(item.Note.Recording.CreatedUtc).LocalDateTime.Date;

    private static bool Contains(string? value, string text) =>
        value is not null && value.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    private static string Count(int value, string singular, string plural) =>
        $"{value} {(value == 1 ? singular : plural)}";

    private static string FormatTotal(TimeSpan total)
    {
        int minutes = (int)Math.Round(total.TotalMinutes, MidpointRounding.AwayFromZero);
        if (minutes >= 60)
        {
            int hours = minutes / 60;
            int rest = minutes % 60;
            return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
        }

        return $"{minutes} min";
    }

    /// <summary>Ejecuta una escritura del catálogo fuera del hilo de interfaz.</summary>
    private Task WriteAsync(Action action) =>
        BackgroundTask.OffUiAsync(Dispatcher, () =>
        {
            action();
            return true;
        });

    private async Task ExportPhotoJpeg(long photoId, string destination)
    {
        CollectionSession session = _services.Session
            ?? throw new InvalidOperationException("No hay ninguna colección abierta.");
        string temp = Path.Combine(Path.GetTempPath(), "argos-audio-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var exporter = new JpegExporter(session);
            ExportResult result = await exporter.ExportAsync(new[] { photoId },
                new JpegExportOptions(temp, 1600, 85, NamePattern.Original), null, CancellationToken.None)
                .ConfigureAwait(false);
            string? produced = Directory.EnumerateFiles(temp).FirstOrDefault();
            if (produced is null)
            {
                throw new InvalidOperationException(result.Errors.FirstOrDefault()
                    ?? "El exportador no ha creado la foto.");
            }

            File.Copy(produced, destination, overwrite: false);
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Un temporal que no se puede borrar no debe tumbar la exportación.
            }
        }
    }

    partial void OnGroupByChanged(AudioNotesGrouping value)
    {
        Rebuild();
        OnPropertyChanged(nameof(GroupingIndex));
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnOrderByChanged(AudioNotesOrder value)
    {
        Rebuild();
        OnPropertyChanged(nameof(OrderIndex));
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnOnlyUnlistenedChanged(bool value) => FilterChanged();

    partial void OnOnlyShortChanged(bool value) => FilterChanged();

    partial void OnOnlyLongChanged(bool value) => FilterChanged();

    partial void OnOnlyTitledChanged(bool value) => FilterChanged();

    partial void OnOnlyWithTextChanged(bool value) => FilterChanged();

    partial void OnOnlyPendingChanged(bool value) => FilterChanged();

    partial void OnFolderFilterChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedFolder));
        FilterChanged();
    }

    partial void OnPersonFilterChanged(long? value)
    {
        _personFilterName = value is long id
            ? People.FirstOrDefault(person => person.Id == id)?.Name
            : null;
        OnPropertyChanged(nameof(SelectedPerson));
        FilterChanged();
    }

    partial void OnDateFromChanged(DateTime? value) => FilterChanged();

    partial void OnDateToChanged(DateTime? value) => FilterChanged();

    partial void OnSearchTextChanged(string value)
    {
        if (Dispatcher is not null)
        {
            BackgroundTask.Run(ReloadAsync(), _services,
                "No puedo buscar en las notas", "La búsqueda en las notas no se ha podido completar");
        }
        else
        {
            Rebuild();
        }

        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedRowChanged(AudioNoteListItem? value)
    {
        _selectionId = value?.RecordingId;
        if (!_suppressOpenOnSelection && value is not null &&
            _audio.CurrentRow?.RecordingId != value.RecordingId)
        {
            // Abre la foto por la nota pulsada, no siempre por la primera de la foto.
            BackgroundTask.Run(_audio.OpenPhoto(value.PhotoId, playFirst: false,
                seekSegmentRecordingId: value.RecordingId), _services,
                "No puedo abrir la nota", "La nota no se ha podido cargar");
        }

        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FilterChanged()
    {
        Rebuild();
        NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    private int IndexOf(AudioNoteListItem row)
    {
        for (int index = 0; index < Notes.Count; index++)
        {
            if (Notes[index].RecordingId == row.RecordingId)
                return index;
        }

        return -1;
    }

    private void RaiseSelectionChanged()
    {
        foreach (AudioNoteListItem item in _allItems.Values)
            item.IsSelected = _selection.Contains(item);
        OnPropertyChanged(nameof(Selection));
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasMultipleSelection));
    }

    /// <inheritdoc />
    public NavigationState Capture() => new()
    {
        Screen = Screen.AudioNotes,
        AudioNotesText = SearchText,
        AudioNotesRecordingId = SelectedRow?.RecordingId,
    };

    /// <inheritdoc />
    public void Restore(NavigationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        SearchText = state.AudioNotesText ?? string.Empty;
        BackgroundTask.Run(RestoreAsync(state), _services,
            "No puedo restaurar las notas", "La pantalla de notas no se ha podido restaurar");
    }

    private async Task RestoreAsync(NavigationState state)
    {
        await ReloadAsync().ConfigureAwait(true);
        if (state.AudioNotesRecordingId is long id && _allItems.TryGetValue(id, out AudioNoteListItem? row))
            SelectRowSilently(row);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _playback.Ended -= OnPlaybackEnded;
        if (_transcription is not null)
        {
            _transcription.RecordingTranscribed -= OnRecordingTranscribed;
            _transcription.ProgressChanged -= OnTranscriptionProgress;
        }
        if (_services.AudioNotes is { } notes)
            notes.Changed -= OnAudioNotesChanged;
        _exportCts?.Cancel();
        Whisper.PropertyChanged -= OnWhisperPropertyChanged;
        Whisper.Dispose();
        _audio.Dispose();
    }

    private sealed record ReloadData(AudioNote[] Notes, OrphanAudioFile[] Orphans,
        Dictionary<long, string[]> Persons, Dictionary<long, TranscriptHit> Hits, AudioNotesPerson[] People);
}

/// <summary>Persona del filtro de la lista de notas.</summary>
public sealed record AudioNotesPerson(long Id, string Name)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}
