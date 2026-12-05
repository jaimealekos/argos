using System.Globalization;
using System.IO;
using Argos.App.Negatives;
using Argos.App.Shell;
using Argos.Core.Audio;
using Argos.Core.Dates;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>Una persona identificada en la selección actual, con su retrato.</summary>
public sealed record PersonRow(long PersonId, string Name, long? FaceId);

/// <summary>Una grabación de la foto, lista para la lista del panel de información.</summary>
public sealed record RecordingRow(long Id, long PhotoId, string Title, string Subtitle, string Path);

/// <summary>Datos del carrete al que pertenece la foto seleccionada (propuesta 27).</summary>
public sealed record NegativeInfo(
    string Code, string StatusText, string? StatusColor, string? Camera, string? Film, string? Iso,
    string? Loaded, string? Finished, string? Developed, string? Lab, string? Archive, string? Notes,
    string RollId);

/// <summary>
/// Panel «Datos de la foto» (docs/DISENO.md §8.2.6): metadatos, personas, valoración,
/// escoger, color, lugar, nota y grabaciones de la foto o de la selección.
/// </summary>
public partial class InfoPanelViewModel : ObservableObject, IDisposable
{
    private const string DataOpenKey = "browser.dataOpen";
    private const string DataHeightKey = "browser.dataHeight";

    /// <summary>Alto mínimo del panel de datos abierto (`Argos.Height.DataPanelMin`).</summary>
    public const double MinDataHeight = 160;

    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private IReadOnlyList<long> _selection = Array.Empty<long>();
    private bool _loading;
    private int _photosVersion;
    private bool _disposed;
    private bool _suppressPhotosChanged;
    private System.Windows.Threading.DispatcherTimer? _noteDebounce;

    /// <summary>Crea el panel de información sobre el estado compartido.</summary>
    public InfoPanelViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        isDataOpen = LoadIsDataOpen();
        dataHeight = LoadDataHeight();
        _services.PhotosChanged += OnPhotosChanged;
    }

    /// <summary>
    /// Despachador de la interfaz; null en pruebas sin WPF. Inyectable, como en la rejilla y la
    /// vista previa.
    /// </summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }
        = System.Windows.Application.Current?.Dispatcher;

    /// <summary>La vista previa pide abrir el reproductor en la nota de una foto.</summary>
    public event EventHandler<long>? ListenRequested;

    /// <summary>Suelta el aviso compartido al descargar el panel.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.PhotosChanged -= OnPhotosChanged;
        _noteDebounce?.Stop();
        _noteDebounce = null;
    }

    /// <summary>
    /// Pruebas: sustituye la reproducción real de una grabación. En la aplicación se usa
    /// un <see cref="VoicePlayer"/>.
    /// </summary>
    internal Action<string>? PlaybackHook { get; set; }

    /// <summary>Indica si el panel de datos está desplegado (teclas I o F9); persiste en la colección.</summary>
    [ObservableProperty]
    private bool isDataOpen;

    /// <summary>
    /// Alto del panel de datos en píxeles cuando está desplegado; 0 = mitad y mitad.
    /// Lo fija la vista al soltar el divisor.
    /// </summary>
    [ObservableProperty]
    private double dataHeight;

    /// <summary>Título: nombre de fichero o «N fotos seleccionadas».</summary>
    [ObservableProperty]
    private string titleText = "Elige una foto para ver sus datos";

    /// <summary>Nombre de fichero (una sola foto).</summary>
    [ObservableProperty]
    private string? fileName;

    /// <summary>Carpeta de la foto (una sola foto).</summary>
    [ObservableProperty]
    private string? folderName;

    /// <summary>Fecha legible o «Sin fecha».</summary>
    [ObservableProperty]
    private string? dateText;

    /// <summary>Dimensiones «ancho × alto».</summary>
    [ObservableProperty]
    private string? dimensionsText;

    /// <summary>Lugar jerárquico («España › Madrid»), o null.</summary>
    [ObservableProperty]
    private string? placePath;

    /// <summary>Nota de la foto (una sola foto).</summary>
    [ObservableProperty]
    private string? note;

    /// <summary>Estrellas comunes; -1 si son mixtas.</summary>
    [ObservableProperty]
    private int rating;

    /// <summary>Indica si las fotos seleccionadas tienen valoraciones distintas.</summary>
    [ObservableProperty]
    private bool hasMixedRating;

    /// <summary>Decisión común; <see cref="Pick.None"/> si es mixta.</summary>
    [ObservableProperty]
    private Pick pick;

    /// <summary>Indica si las fotos seleccionadas tienen decisiones distintas.</summary>
    [ObservableProperty]
    private bool hasMixedPick;

    /// <summary>Color común; <see cref="ColorLabel.None"/> si es mixto.</summary>
    [ObservableProperty]
    private ColorLabel color;

    /// <summary>Indica si las fotos seleccionadas tienen colores distintos.</summary>
    [ObservableProperty]
    private bool hasMixedColor;

    /// <summary>Personas identificadas en la selección.</summary>
    [ObservableProperty]
    private IReadOnlyList<PersonRow> people = Array.Empty<PersonRow>();

    /// <summary>Grabaciones de la foto (una sola foto).</summary>
    [ObservableProperty]
    private IReadOnlyList<RecordingRow> recordings = Array.Empty<RecordingRow>();

    /// <summary>Carrete de la foto, o null si no es de una colección de negativos o no está enlazada.</summary>
    [ObservableProperty]
    private NegativeInfo? negativeInfo;

    /// <summary>Motivo por el que no se puede mostrar la imagen, o null.</summary>
    [ObservableProperty]
    private string? imageError;

    /// <summary>Indica si la colección es de solo lectura.</summary>
    [ObservableProperty]
    private bool isReadOnly;

    /// <summary>Indica si hay más de una foto seleccionada.</summary>
    public bool IsMultiple => _selection.Count > 1;

    /// <summary>Estrellas para el panel: llenas y vacías, o «—» si son mixtas.</summary>
    public string RatingStarsText => HasMixedRating ? "—" : new string('★', Math.Max(0, Rating)) + new string('☆', Math.Max(0, 5 - Rating));

    /// <summary>Identificadores de la selección actual.</summary>
    public IReadOnlyList<long> Selection => _selection;

    /// <summary>«1 foto», «12 fotos» o vacío sin selección; lo pinta la cabecera del panel de datos.</summary>
    public string SelectionCountText => _selection.Count switch
    {
        0 => string.Empty,
        1 => "1 foto",
        int count => $"{count} fotos",
    };

    /// <summary>Muestra el detalle de una foto o el resumen de una selección múltiple.</summary>
    public void Show(IReadOnlyList<long> selection)
    {
        _loading = true;
        try
        {
            _selection = selection?.Where(id => id > 0).Distinct().ToArray() ?? Array.Empty<long>();
            IsReadOnly = _services.Session?.ReadOnly ?? true;
            ImageError = null;

            if (_services.Session is null || _selection.Count == 0)
            {
                Clear();
                return;
            }

            _services.TryWithDatabase(session =>
            {
                Catalog catalog = session.Db.Catalog;
                IReadOnlyDictionary<long, Photo> byId = catalog.GetPhotosByIds(_selection);
                var photos = new List<Photo>();
                foreach (long id in _selection)
                {
                    if (byId.TryGetValue(id, out Photo? photo))
                        photos.Add(photo);
                }

                if (photos.Count == 0)
                {
                    Clear();
                    return;
                }

                TitleText = photos.Count == 1 ? photos[0].FileName : $"{photos.Count} fotos seleccionadas";
                Rating = CommonRating(photos, out bool mixedRating);
                HasMixedRating = mixedRating;
                Pick = CommonPick(photos, out bool mixedPick);
                HasMixedPick = mixedPick;
                Color = CommonColor(photos, out bool mixedColor);
                HasMixedColor = mixedColor;

                Photo first = photos[0];
                FileName = photos.Count == 1 ? first.FileName : null;
                FolderName = photos.Count == 1 ? catalog.GetFolder(RelPath.Parent(first.RelPath))?.Name : null;
                DimensionsText = photos.Count == 1 ? $"{first.Width} × {first.Height}" : null;
                DateText = photos.Count == 1 ? FormatDate(first, catalog) : null;
                PlacePath = photos.Count == 1 && first.PlaceId is long placeId ? catalog.PlacePath(placeId) : null;
                Note = photos.Count == 1 ? first.Note : null;
                Recordings = photos.Count == 1 ? LoadRecordings(catalog, first.Id) : Array.Empty<RecordingRow>();
                NegativeInfo = photos.Count == 1 ? LoadNegativeInfo(first.Id) : null;
                People = photos.Count == 1 ? LoadPeople(catalog, _selection) : LoadCommonPeople(catalog, _selection, photos.Count);
            });
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(nameof(IsMultiple));
        OnPropertyChanged(nameof(Selection));
        OnPropertyChanged(nameof(SelectionCountText));
    }

    /// <summary>Fija las estrellas de toda la selección.</summary>
    public void SetRating(int rating)
    {
        if (_selection.Count == 0 || IsReadOnly)
            return;
        TaggingCommands.SetRating(_services, _selection, rating);
        Show(_selection);
    }

    /// <summary>Fija la decisión de toda la selección.</summary>
    public void SetPick(Pick pick)
    {
        if (_selection.Count == 0 || IsReadOnly)
            return;
        TaggingCommands.SetPick(_services, _selection, pick);
        Show(_selection);
    }

    /// <summary>Fija el color de toda la selección.</summary>
    public void SetColor(ColorLabel color)
    {
        if (_selection.Count == 0 || IsReadOnly)
            return;
        TaggingCommands.SetColor(_services, _selection, color);
        Show(_selection);
    }

    /// <summary>Guarda la nota de la foto (una sola). Deshacible.</summary>
    public void SetNote(string? note)
    {
        if (_services.Session is null || _selection.Count != 1 || IsReadOnly)
            return;

        try
        {
            if (!_services.TryWithDatabase(session => session.Db.Catalog.SetPhotoNote(
                    _selection[0], string.IsNullOrWhiteSpace(note) ? null : note.Trim())))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        // El aviso lo provoca esta misma nota: releerla recortaría el texto mientras se escribe.
        _suppressPhotosChanged = true;
        try
        {
            _services.RaisePhotosChanged(new[] { _selection[0] });
        }
        finally
        {
            _suppressPhotosChanged = false;
        }
    }

    /// <summary>Fija el lugar de la selección a partir de una ruta jerárquica («España › Madrid»).</summary>
    public void SetPlace(string? placePath)
    {
        if (_services.Session is null || _selection.Count == 0 || IsReadOnly)
            return;

        long? placeId = null;
        if (!string.IsNullOrWhiteSpace(placePath))
        {
            string[] parts = placePath.Split(new[] { '›', '>' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim()).Where(part => part.Length > 0).ToArray();
            if (parts.Length > 0)
            {
                placeId = _services.TryWithDatabase<long?>(session => session.Db.Catalog.EnsurePlace(parts));
            }
        }

        try
        {
            if (!_services.TryWithDatabase(session => session.Db.Catalog.SetPhotoPlace(_selection, placeId)))
                return;
        }
        catch (ReadOnlyCatalogException)
        {
            return;
        }

        _services.RaisePhotosChanged(_selection);
        Show(_selection);
    }

    /// <summary>
    /// Registra que la vista previa de una foto no se puede leer. Solo se aplica si esa foto es
    /// la única seleccionada; el motivo se muestra tal cual.
    /// </summary>
    public void SetImageError(long photoId, string? message)
    {
        if (_selection.Count == 1 && _selection[0] == photoId)
            ImageError = message;
    }

    /// <summary>Pide un lugar jerárquico al usuario y lo aplica a la selección.</summary>
    public void RequestPlace()
    {
        if (_services.Session is null || _selection.Count == 0 || IsReadOnly)
            return;

        string? text = _services.Dialogs.Prompt("Lugar de la foto", "España › Madrid › Casa", PlacePath);
        if (text is null)
            return;

        SetPlace(text);
    }

    /// <summary>Reproduce una grabación de la foto.</summary>
    [RelayCommand]
    private async Task PlayRecording(RecordingRow row)
    {
        if (row is null)
            return;

        if (PlaybackHook is { } hook)
        {
            hook(row.Path);
            return;
        }

        if (ListenRequested is not null)
        {
            ListenRequested(this, row.PhotoId);
            return;
        }

        long recordingId = row.Id;
        AudioNote? note = await BackgroundTask.OffUiAsync(Dispatcher,
            () => _services.AudioNotes?.All().FirstOrDefault(item => item.Recording.Id == recordingId))
            .ConfigureAwait(true);
        if (note is null)
        {
            _services.Dialogs.ShowError("No puedo reproducir esta nota",
                "La nota ya no está en la colección. Actualiza la selección y vuelve a intentarlo.");
            return;
        }

        try
        {
            _services.Playback.Open(note, play: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo reproducir esta nota", ex.Message);
        }
    }

    partial void OnRatingChanged(int value) => OnPropertyChanged(nameof(RatingStarsText));

    partial void OnHasMixedRatingChanged(bool value) => OnPropertyChanged(nameof(RatingStarsText));

    partial void OnNoteChanged(string? value)
    {
        if (_loading)
            return;

        // Guarda al perder el foco (la vista llama a SetNote) o 1 s después de dejar de teclear.
        if (System.Windows.Application.Current is null)
        {
            SetNote(value);
            return;
        }

        _noteDebounce ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _noteDebounce.Stop();
        _noteDebounce.Tick -= OnNoteDebounceTick;
        _noteDebounce.Tick += OnNoteDebounceTick;
        _noteDebounce.Start();
    }

    private void OnNoteDebounceTick(object? sender, EventArgs e)
    {
        _noteDebounce?.Stop();
        SetNote(Note);
    }

    partial void OnIsDataOpenChanged(bool value)
    {
        if (_services.Session is null)
            return;

        try
        {
            _services.TryWithDatabase(session => session.Db.Catalog.SetSetting(DataOpenKey, value ? "1" : "0"));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura el estado del panel no persiste.
        }
    }

    /// <summary>Guarda el alto del panel de datos al soltar el divisor (0 = mitad y mitad).</summary>
    public void SaveDataHeight(double height)
    {
        DataHeight = height > 0 ? Math.Max(MinDataHeight, height) : 0;
        _services.ViewState.SetDivider(DataHeightKey, DataHeight);
    }

    private bool LoadIsDataOpen()
    {
        if (_services.Session is null)
            return false;

        return _services.TryWithDatabase(session =>
            string.Equals(session.Db.Catalog.GetSetting(DataOpenKey), "1", StringComparison.Ordinal));
    }

    private double LoadDataHeight()
    {
        double? stored = _services.ViewState.GetDivider(DataHeightKey);
        return stored is double height && height >= MinDataHeight ? height : 0;
    }

    /// <summary>
    /// Si cambió alguna de las fotos seleccionadas, relee sus datos. El aviso puede llegar de un
    /// hilo de fondo: se retoma en el de interfaz y una versión descarta avisos ya superados.
    /// </summary>
    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids)
    {
        if (_disposed || _suppressPhotosChanged || _selection.Count == 0)
            return;

        if (!ids.Any(id => _selection.Contains(id)))
            return;

        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnPhotosChanged(sender, ids));
            return;
        }

        int version = Interlocked.Increment(ref _photosVersion);
        ApplyPhotosChanged(version);
    }

    private void ApplyPhotosChanged(int version)
    {
        if (version != Volatile.Read(ref _photosVersion))
            return;
        Show(_selection);
    }

    private void Clear()
    {
        TitleText = "Elige una foto para ver sus datos";
        FileName = null;
        FolderName = null;
        DateText = null;
        DimensionsText = null;
        PlacePath = null;
        Note = null;
        Rating = 0;
        HasMixedRating = false;
        Pick = Pick.None;
        HasMixedPick = false;
        Color = ColorLabel.None;
        HasMixedColor = false;
        People = Array.Empty<PersonRow>();
        Recordings = Array.Empty<RecordingRow>();
        NegativeInfo = null;
        ImageError = null;
    }

    private NegativeInfo? LoadNegativeInfo(long photoId)
    {
        RollLink? roll = _services.Negatives?.RollForPhoto(photoId);
        if (roll is null)
            return null;

        return new NegativeInfo(
            roll.Code, roll.Status, RollStatusColors.For(roll.Status), Empty(roll.Camera), Empty(roll.Film),
            Empty(roll.Iso), Empty(roll.Loaded), Empty(roll.Finished), Empty(roll.Developed),
            Empty(roll.Lab), Empty(roll.Archive), Empty(roll.Notes), roll.Id);
    }

    private static string? Empty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int CommonRating(IReadOnlyList<Photo> photos, out bool mixed)
    {
        int first = photos[0].Rating;
        mixed = photos.Any(photo => photo.Rating != first);
        return mixed ? -1 : first;
    }

    private static Pick CommonPick(IReadOnlyList<Photo> photos, out bool mixed)
    {
        Pick first = photos[0].Pick;
        mixed = photos.Any(photo => photo.Pick != first);
        return mixed ? Pick.None : first;
    }

    private static ColorLabel CommonColor(IReadOnlyList<Photo> photos, out bool mixed)
    {
        ColorLabel first = photos[0].Color;
        mixed = photos.Any(photo => photo.Color != first);
        return mixed ? ColorLabel.None : first;
    }

    private static IReadOnlyList<PersonRow> LoadPeople(Catalog catalog, IReadOnlyList<long> ids)
    {
        var people = new List<PersonRow>();
        var seen = new HashSet<long>();
        foreach (long id in ids)
        {
            foreach (Face face in catalog.GetFacesForPhoto(id))
            {
                if (face.State != FaceState.Confirmed || face.PersonId is not long personId)
                    continue;
                if (!seen.Add(personId))
                    continue;
                string name = catalog.GetPerson(personId)?.Name ?? personId.ToString(CultureInfo.InvariantCulture);
                people.Add(new PersonRow(personId, name, face.Id));
            }
        }

        return people;
    }

    private static IReadOnlyList<PersonRow> LoadCommonPeople(Catalog catalog, IReadOnlyList<long> ids, int total)
    {
        var counts = new Dictionary<long, int>();
        foreach (long id in ids)
        {
            foreach (Face face in catalog.GetFacesForPhoto(id))
            {
                if (face.State != FaceState.Confirmed || face.PersonId is not long personId)
                    continue;
                counts[personId] = counts.TryGetValue(personId, out int count) ? count + 1 : 1;
            }
        }

        var people = new List<PersonRow>();
        foreach (KeyValuePair<long, int> entry in counts.OrderByDescending(pair => pair.Value))
        {
            string name = catalog.GetPerson(entry.Key)?.Name ?? entry.Key.ToString(CultureInfo.InvariantCulture);
            people.Add(new PersonRow(entry.Key, $"{name} · {entry.Value} de {total}", null));
        }

        return people;
    }

    private IReadOnlyList<RecordingRow> LoadRecordings(Catalog catalog, long photoId)
    {
        IReadOnlyList<Recording> rows = catalog.GetRecordings(photoId);
        var recordings = new List<RecordingRow>(rows.Count);
        string audioDir = _services.Session?.AudioDir ?? string.Empty;
        for (int index = 0; index < rows.Count; index++)
        {
            Recording recording = rows[index];
            string subtitle = $"{FormatDuration(recording.DurationMs)} · " +
                DateTimeOffset.FromUnixTimeSeconds(recording.CreatedUtc).LocalDateTime.ToString("d MMM yyyy", Spanish);
            recordings.Add(new RecordingRow(recording.Id, photoId, $"Grabación {index + 1}", subtitle,
                Path.Combine(audioDir, recording.FileName)));
        }

        return recordings;
    }

    private static string FormatDuration(int milliseconds)
    {
        TimeSpan duration = TimeSpan.FromMilliseconds(milliseconds);
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", Spanish)
            : duration.ToString(@"m\:ss", Spanish);
    }

    private static string FormatDate(Photo photo, Catalog catalog)
    {
        // La fecha del EXIF manda; con precisión de año (1 de enero a las 00:00:00) se muestra solo
        // el año y, con precisión de día, completa con la hora. Si falta, se recurre a la fecha de
        // la carpeta con su precisión (lógica compartida en EffectiveDate).
        if (EffectiveDate.FromTaken(photo.Taken) is { } exif)
        {
            if (exif.Precision == DatePrecision.Year)
                return exif.ToText(Spanish)!;
            if (EffectiveDate.TryParseTaken(photo.Taken, out DateTime taken))
                return taken.ToString("d 'de' MMMM 'de' yyyy, HH:mm", Spanish);
        }

        if (EffectiveDate.FromFolder(RelPath.Parent(photo.RelPath)) is { } folderDate)
            return $"{folderDate.ToText(Spanish)} (de la carpeta)";

        return "Sin fecha";
    }
}
