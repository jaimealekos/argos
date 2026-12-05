using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Argos.App.Shell;
using Argos.App.Viewer;
using Argos.Core.Dates;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>
/// Una foto seleccionada para la vista previa: identificador, nombre visible y los datos que
/// pinta la cabecera (§14.5): carpeta y fecha efectiva.
/// </summary>
public sealed record PreviewItem(long PhotoId, string FileName)
{
    /// <summary>Carpeta que la contiene, relativa a la colección, o null si no se conoce.</summary>
    public string? FolderRelPath { get; init; }

    /// <summary>Nombre de la carpeta que la contiene, o null si no se conoce.</summary>
    public string? FolderName { get; init; }

    /// <summary>Fecha efectiva ya formateada («1 de enero de 1990»), o null si no se conoce.</summary>
    public string? DateText { get; init; }
}

/// <summary>
/// Vista previa grande de la pantalla Principal (docs/DISENO.md §8.2.5): una foto entera, o un
/// mosaico de 2 a <see cref="MosaicMax"/> con el reparto que deja cada foto lo mayor posible.
/// Las imágenes se sirven de la caché de miniaturas mientras la celda quepa en ella y, si no, se
/// decodifican en segundo plano a la resolución de la celda, entregadas una a una.
/// </summary>
public partial class PreviewPanelViewModel : ObservableObject, IDisposable
{
    /// <summary>Ajuste donde Carpetas, Línea temporal y Personas guardan si la vista previa está abierta.</summary>
    public const string DefaultOpenKey = "browser.previewOpen";

    private readonly string _openKey;
    private readonly bool _openByDefault;

    /// <summary>Ancho mínimo de imagen para pintar la píldora con el nombre (`Argos.Preview.NameMinCell`).</summary>
    public const double NameMinCell = 120;

    /// <summary>Tope de fotos del mosaico (`Argos.Preview.MosaicMax`).</summary>
    public const int MosaicMax = MosaicLayout.DefaultMax;

    /// <summary>Lado máximo que sirve la caché de miniaturas antes de decodificar.</summary>
    private const int ThumbnailMaxEdge = 512;

    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Espera sin cambios de selección antes de decodificar (`Argos.Duration.PreviewSettle`).</summary>
    internal static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>Umbral para encender el indicador de carga (`Argos.Duration.PreviewBusy`).</summary>
    internal static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Tamaño mínimo del rectángulo de una cara manual, en proporción a la imagen mostrada: un
    /// arrastre menor cuenta como un clic y no abre la caja de nombre.
    /// </summary>
    public const double MinFaceRectSize = 0.01;

    private readonly AppServices _services;
    private CancellationTokenSource? _cts;
    private double _canvasWidth;
    private double _canvasHeight;
    private MosaicArrangement _arrangement;
    private bool _imagesStarted;
    private bool _forceLoad = true;
    private int _loadedEdge;
    private bool _disposed;
    private Task _pendingFaces = Task.CompletedTask;
    private int _facesToken;
    private bool _syncingShowFaces;
    private readonly List<PreviewItem> _shown = new();
    private Task _pendingHeader = Task.CompletedTask;
    private int _headerVersion;
    private Task _pendingPeople = Task.CompletedTask;
    private int _peopleToken;
    private IReadOnlyList<string> _peopleNames = Array.Empty<string>();
    private bool _savingFace;
    private Task _pendingFaceCommit = Task.CompletedTask;

    /// <summary>
    /// Crea la vista previa sobre el estado compartido. <paramref name="openKey"/> es el ajuste que
    /// guarda si está abierta y <paramref name="openByDefault"/> su valor cuando aún no se guardó.
    /// </summary>
    public PreviewPanelViewModel(AppServices services, string openKey = DefaultOpenKey, bool openByDefault = true)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _openKey = openKey;
        _openByDefault = openByDefault;
        Dispatcher = System.Windows.Application.Current?.Dispatcher;
        isOpen = LoadIsOpen();
        showFaces = _services.ShowFaces.Read();
        _services.ShowFaces.Changed += OnSharedShowFacesChanged;
        _services.PhotosChanged += OnPhotosChanged;
    }

    /// <summary>
    /// Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas), en cuyo caso las
    /// imágenes se aplican en el hilo que llama. Inyectable en pruebas.
    /// </summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }

    /// <summary>Pruebas: sustituye la decodificación por una tarea controlada.</summary>
    internal Func<PreviewTile, int, CancellationToken, Task<BitmapSource?>>? DecodeHook { get; set; }

    /// <summary>Pruebas visuales: sustituye la caché de miniaturas por bitmaps sintéticos.</summary>
    internal Func<long, BitmapSource?>? ThumbnailHook { get; set; }

    /// <summary>Pruebas: anula la espera de asentamiento para no depender del reloj.</summary>
    internal TimeSpan? SettleDelayOverride { get; set; }

    /// <summary>Escala de píxeles del monitor; la fija la vista.</summary>
    public double PixelsPerDip { get; set; } = 1;

    /// <summary>La columna de vista previa está visible; persiste en la colección.</summary>
    [ObservableProperty]
    private bool isOpen;

    /// <summary>Celdas del mosaico, en orden de la rejilla.</summary>
    [ObservableProperty]
    private IReadOnlyList<PreviewTile> tiles = Array.Empty<PreviewTile>();

    /// <summary>Título de la cabecera: nombre de fichero o «N fotos seleccionadas».</summary>
    [ObservableProperty]
    private string title = "Vista previa";

    /// <summary>Fecha efectiva de la cabecera; solo con una foto y si se conoce (§14.5).</summary>
    [ObservableProperty]
    private string? headerDate;

    /// <summary>Carpeta común de la selección, relativa; null si no comparten o no hay selección.</summary>
    [ObservableProperty]
    private string? folderRelPath;

    /// <summary>Nombre de la carpeta común de la selección, o null.</summary>
    [ObservableProperty]
    private string? folderName;

    /// <summary>Descripción emergente del nombre: el título y, si la hay, la fecha (§14.5).</summary>
    [ObservableProperty]
    private string? headerToolTip;

    /// <summary>No hay selección: se pinta el estado vacío.</summary>
    [ObservableProperty]
    private bool isEmpty = true;

    /// <summary>La carga tarda más de 500 ms: se pinta el indicador de progreso (§8.2.5).</summary>
    [ObservableProperty]
    private bool isBusy;

    /// <summary>Mostrar u ocultar los rectángulos de cara (tarea 30); preferencia compartida con el visor.</summary>
    [ObservableProperty]
    private bool showFaces;

    /// <summary>Hay selección: el conmutador de caras se puede usar.</summary>
    public bool CanToggleFaces => !IsEmpty;

    /// <summary>Hay una cara manual pendiente de nombrar: se pinta el rectángulo y la caja de texto.</summary>
    [ObservableProperty]
    private bool isFaceLabelOpen;

    /// <summary>Nombre escrito en la caja de la cara manual.</summary>
    [ObservableProperty]
    private string faceName = string.Empty;

    /// <summary>Persona existente que completa el texto escrito, o null si no hay sugerencia.</summary>
    [ObservableProperty]
    private string? faceNameSuggestion;

    /// <summary>Rectángulo de la cara manual en coordenadas normalizadas de la imagen mostrada.</summary>
    [ObservableProperty]
    private NormRect? faceDraftRect;

    /// <summary>Foto a la que pertenece la cara manual en curso.</summary>
    public long FaceDraftPhotoId { get; private set; }

    /// <summary>Hay una sugerencia que Intro puede aceptar.</summary>
    public bool HasFaceNameSuggestion => FaceNameSuggestion is not null;

    /// <summary>Número total de fotos seleccionadas (puede superar el tope).</summary>
    public int Total { get; private set; }

    /// <summary>Fotos que se ven en el mosaico (≤ <see cref="MosaicMax"/>).</summary>
    public int Shown => Tiles.Count;

    /// <summary>Hay más de una foto seleccionada.</summary>
    public bool IsMultiple => Total > 1;

    /// <summary>Nombre accesible del lienzo para el lector de pantalla (§8.2.5).</summary>
    public string AutomationName
    {
        get
        {
            if (Total == 0)
                return "Vista previa";

            if (Total == 1 && Tiles.Count > 0)
                return $"Vista previa: {Tiles[0].FileName}";

            string names = string.Join(", ", Tiles.Take(MosaicMax).Select(tile => tile.FileName));
            return $"Vista previa: {Total} fotos, {names}";
        }
    }

    /// <summary>Muestra la selección: una foto entera o el mosaico calculado.</summary>
    public void Show(IReadOnlyList<PreviewItem> photos)
    {
        var all = new List<PreviewItem>(photos?.Count ?? 0);
        var seen = new HashSet<long>();
        if (photos is not null)
        {
            foreach (PreviewItem photo in photos)
            {
                if (photo is null || photo.PhotoId <= 0 || !seen.Add(photo.PhotoId))
                    continue;
                all.Add(photo);
            }
        }

        if (all.Count == 0)
        {
            Clear();
            return;
        }

        CommitFaceLabelOnLeave();
        CancelFaceLabel();
        CancelPending();
        Interlocked.Increment(ref _headerVersion);
        _shown.Clear();
        _shown.AddRange(all);
        Total = all.Count;
        Tiles = all.Take(MosaicMax).Select(item => new PreviewTile(item.PhotoId, item.FileName)).ToArray();
        // Las caras se leen aparte, en segundo plano, para no retrasar el pintado del mosaico.
        ReloadFaces();
        Title = all.Count == 1 ? all[0].FileName : BuildTitle(all.Count);
        ApplyHeader(all);
        IsEmpty = false;
        IsBusy = false;
        _forceLoad = true;
        _imagesStarted = false;
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(IsMultiple));
        OnPropertyChanged(nameof(AutomationName));
        Layout();
    }

    /// <summary>
    /// Actualiza solo los datos de la cabecera (fecha y carpeta) sin tocar el mosaico ni recargar
    /// las imágenes; la usa la pantalla cuando la fecha llega de una consulta en segundo plano.
    /// </summary>
    public void SetHeader(IReadOnlyList<PreviewItem> photos)
    {
        var all = new List<PreviewItem>(photos?.Count ?? 0);
        var seen = new HashSet<long>();
        if (photos is not null)
        {
            foreach (PreviewItem photo in photos)
            {
                if (photo is null || photo.PhotoId <= 0 || !seen.Add(photo.PhotoId))
                    continue;
                all.Add(photo);
            }
        }

        _shown.Clear();
        _shown.AddRange(all);
        if (all.Count == 0)
        {
            HeaderDate = null;
            FolderRelPath = null;
            FolderName = null;
            HeaderToolTip = Title;
            return;
        }

        ApplyHeader(all);
    }

    /// <summary>Fija la fecha, la carpeta y la descripción emergente de la cabecera.</summary>
    private void ApplyHeader(IReadOnlyList<PreviewItem> photos)
    {
        HeaderDate = SharedDate(photos);
        FolderRelPath = SharedFolder(photos);
        FolderName = FolderRelPath is null ? null : photos[0].FolderName;
        HeaderToolTip = HeaderDate is null ? Title : $"{Title} · {HeaderDate}";
    }

    /// <summary>Enciende o apaga los rectángulos de cara (tecla F o botón de la cabecera).</summary>
    [RelayCommand]
    private void ToggleFaces() => ShowFaces = !ShowFaces;

    partial void OnShowFacesChanged(bool value)
    {
        ReloadFaces();
        if (!_syncingShowFaces)
            _services.ShowFaces.Persist(value);
    }

    /// <summary>El visor u otra superficie cambiaron la preferencia: la vista previa se pone a la par.</summary>
    private void OnSharedShowFacesChanged(object? sender, bool value)
    {
        if (ShowFaces == value)
            return;

        _syncingShowFaces = true;
        try
        {
            ShowFaces = value;
        }
        finally
        {
            _syncingShowFaces = false;
        }
    }

    partial void OnIsEmptyChanged(bool value) => OnPropertyChanged(nameof(CanToggleFaces));

    /// <summary>Se pueden dibujar caras a mano: la colección no está en solo lectura.</summary>
    public bool CanDrawManualFace => _services.Session is { ReadOnly: false };

    /// <summary>
    /// Abre la caja de nombre para una cara dibujada a mano sobre la única foto mostrada. Devuelve
    /// false (sin cambiar nada) si la colección es de solo lectura, el mosaico tiene varias fotos,
    /// la foto no es la mostrada o el rectángulo no llega al mínimo.
    /// </summary>
    public bool BeginManualFace(long photoId, NormRect rect)
    {
        if (!CanDrawManualFace || Tiles.Count != 1 || Tiles[0].PhotoId != photoId)
            return false;

        NormRect clamped = rect.Clamp();
        if (clamped.W < MinFaceRectSize || clamped.H < MinFaceRectSize)
            return false;

        CancelFaceLabel();
        FaceDraftPhotoId = photoId;
        FaceDraftRect = clamped;
        FaceName = string.Empty;
        FaceNameSuggestion = null;
        IsFaceLabelOpen = true;
        _pendingPeople = LoadPeopleAsync();
        BackgroundTask.Run(_pendingPeople, _services,
            "No puedo leer las personas", "Los nombres para el autocompletado no se han podido cargar");
        return true;
    }

    /// <summary>
    /// Intro en la caja de nombre: sin sugerencia, guarda la cara con el nombre escrito; con
    /// sugerencia visible, primero la acepta y deja que un segundo Intro guarde.
    /// </summary>
    public async Task<bool> AcceptFaceNameAsync()
    {
        if (!IsFaceLabelOpen || FaceDraftRect is not NormRect rect || FaceDraftPhotoId <= 0 || _savingFace)
            return false;

        string name = (FaceName ?? string.Empty).Trim();
        if (name.Length == 0)
            return false;

        if (FaceNameSuggestion is { } suggestion && !string.Equals(name, suggestion, StringComparison.Ordinal))
        {
            AcceptFaceNameSuggestion();
            return false;
        }

        return await SaveFaceAsync(FaceDraftPhotoId, rect, name).ConfigureAwait(true);
    }

    /// <summary>
    /// Clic en la sugerencia: la lleva al campo sin guardar, igual que el primer Intro con
    /// sugerencia. Devuelve false si no hay ninguna pendiente.
    /// </summary>
    public bool AcceptFaceNameSuggestion()
    {
        if (!IsFaceLabelOpen || _savingFace || FaceNameSuggestion is not { } suggestion)
            return false;

        FaceName = suggestion;
        return true;
    }

    /// <summary>
    /// La caja de nombre pierde el foco por un clic fuera o un cambio de foto o de pantalla. Vacía
    /// o solo espacios se descarta como Esc; con texto se guarda tal cual, sin aceptar la
    /// sugerencia pendiente (tarea 96).
    /// </summary>
    public async Task<bool> CommitOrCancelOnFocusLostAsync()
    {
        if (!IsFaceLabelOpen || _savingFace)
            return false;

        string name = (FaceName ?? string.Empty).Trim();
        if (name.Length == 0 || FaceDraftRect is not NormRect rect || FaceDraftPhotoId <= 0)
        {
            CancelFaceLabel();
            return false;
        }

        long photoId = FaceDraftPhotoId;
        bool saved = await SaveFaceAsync(photoId, rect, name).ConfigureAwait(true);
        if (!saved)
            CloseFaceLabelIfCurrent(photoId);
        return saved;
    }

    /// <summary>Guarda la cara manual con el nombre ya decidido y cierra la caja si va bien.</summary>
    private async Task<bool> SaveFaceAsync(long photoId, NormRect rect, string name)
    {
        _savingFace = true;
        try
        {
            bool saved = await SaveManualFaceAsync(photoId, rect, name).ConfigureAwait(true);
            if (saved)
            {
                CloseFaceLabelIfCurrent(photoId);
                ReloadFaces();
                _services.RaiseFacesChanged();
                _services.Dialogs.Toast($"Cara añadida: {name}");
            }
            else
            {
                _services.Dialogs.ShowError("No puedo añadir la cara",
                    "La colección está cerrada o se está cerrando. Vuelve a abrirla y dibuja la cara de nuevo.");
            }

            return saved;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo añadir la cara de la vista previa: {ex.Message}");
            _services.Dialogs.ShowError("No puedo añadir la cara",
                $"La cara no se ha podido guardar: {ex.Message}");
            return false;
        }
        finally
        {
            _savingFace = false;
        }
    }

    /// <summary>Esc: quita el rectángulo y la caja de texto sin guardar nada.</summary>
    public void CancelFaceLabel()
    {
        if (!IsFaceLabelOpen && FaceDraftRect is null)
            return;

        CloseFaceLabel();
    }

    /// <summary>Inserta la cara manual y la confirma con la persona existente o nueva.</summary>
    private async Task<bool> SaveManualFaceAsync(long photoId, NormRect displayRect, string name) =>
        await BackgroundTask.OffUiAsync(Dispatcher, () => _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            int rotation = catalog.GetPhoto(photoId)?.UserRotation ?? 0;
            NormRect stored = FaceRotation.ForStorage(displayRect, rotation);
            Person? existing = FindPerson(catalog.GetPeople(), name);

            using (session.Db.Undo.BeginGroup($"Nombrar cara como {name}"))
            {
                long personId = existing?.Id ?? catalog.CreatePerson(name);
                long faceId = catalog.InsertFace(
                    new NewFace(photoId, stored, null, FaceState.Unconfirmed, FaceSource.Manual, null));
                catalog.AssignFaces(new[] { faceId }, personId);
            }

            return true;
        })).ConfigureAwait(true);

    /// <summary>Cierra la caja solo si sigue mostrando el borrador de la foto que se acaba de guardar.</summary>
    private void CloseFaceLabelIfCurrent(long photoId)
    {
        if (FaceDraftPhotoId == photoId)
            CloseFaceLabel();
    }

    private void CloseFaceLabel()
    {
        IsFaceLabelOpen = false;
        FaceDraftRect = null;
        FaceDraftPhotoId = 0;
        FaceName = string.Empty;
        FaceNameSuggestion = null;
        Interlocked.Increment(ref _peopleToken);
    }

    /// <summary>Lee en segundo plano los nombres existentes para el autocompletado.</summary>
    private async Task LoadPeopleAsync()
    {
        int token = Interlocked.Increment(ref _peopleToken);
        IReadOnlyList<string>? names = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => (IReadOnlyList<string>)session.Db.Catalog.GetPeople()
                .Select(person => person.Name)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList())).ConfigureAwait(true);

        if (names is null || token != Volatile.Read(ref _peopleToken) || !IsFaceLabelOpen)
            return;

        _peopleNames = names;
        UpdateFaceSuggestion();
    }

    private void UpdateFaceSuggestion()
    {
        string typed = NormalizeName(FaceName ?? string.Empty).Trim();
        string? match = null;
        // Si lo escrito ya es el nombre de una persona, no se sugiere otro que lo alargue
        // («Carlos» no propone «Carlos Pérez»): Intro guarda «Carlos» directamente.
        bool exactName = _peopleNames.Any(name => NormalizeName(name).Trim() == typed);
        if (IsFaceLabelOpen && typed.Length > 0 && !exactName)
        {
            string written = (FaceName ?? string.Empty).Trim();
            foreach (string name in _peopleNames)
            {
                if (NormalizeName(name).StartsWith(typed, StringComparison.Ordinal)
                    && !string.Equals(name, written, StringComparison.Ordinal))
                {
                    match = name;
                    break;
                }
            }
        }

        FaceNameSuggestion = match;
    }

    /// <summary>Persona con el mismo nombre sin distinguir mayúsculas ni tildes.</summary>
    private static Person? FindPerson(IReadOnlyList<Person> people, string name)
    {
        string wanted = NormalizeName(name).Trim();
        return people.FirstOrDefault(person =>
            string.Equals(NormalizeName(person.Name).Trim(), wanted, StringComparison.Ordinal));
    }

    private static string NormalizeName(string value)
    {
        string decomposed = value.Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    partial void OnFaceNameChanged(string value) => UpdateFaceSuggestion();

    partial void OnFaceNameSuggestionChanged(string? value) => OnPropertyChanged(nameof(HasFaceNameSuggestion));

    /// <summary>Espera a que termine la lectura de caras en curso; lo usan las pruebas.</summary>
    internal Task WaitForFacesAsync() => _pendingFaces;

    /// <summary>Espera a que termine el guardado iniciado al cambiar de foto o de pantalla; lo usan las pruebas.</summary>
    internal Task WaitForFaceCommitAsync() => _pendingFaceCommit;

    /// <summary>
    /// Al cambiar de foto o de pantalla con la caja abierta se aplica el mismo criterio que al
    /// perder el foco: vacía se descarta y con texto se guarda antes de dejar la foto anterior.
    /// </summary>
    private void CommitFaceLabelOnLeave()
    {
        if (!IsFaceLabelOpen)
            return;

        _pendingFaceCommit = CommitOrCancelOnFocusLostAsync();
        BackgroundTask.Run(_pendingFaceCommit, _services,
            "No puedo añadir la cara", "La cara de la vista previa no se ha podido guardar");
    }

    /// <summary>Espera a que termine la lectura de nombres para el autocompletado; lo usan las pruebas.</summary>
    internal Task WaitForPeopleAsync() => _pendingPeople;

    /// <summary>Espera a que termine la relectura de la fecha de la cabecera; lo usan las pruebas.</summary>
    internal Task WaitForHeaderRefreshAsync() => _pendingHeader;

    /// <summary>Lanza la lectura de caras observando su fallo, sin bloquear el hilo que llama.</summary>
    private void ReloadFaces()
    {
        _pendingFaces = LoadFacesAsync();
        BackgroundTask.Run(_pendingFaces, _services,
            "No puedo leer las caras", "Las caras de la vista previa no se han podido mostrar");
    }

    /// <summary>
    /// Lee en segundo plano las caras de las fotos mostradas y las reparte por sus celdas. Solo
    /// cuando el conmutador está encendido, y descartando el resultado si la selección ya cambió.
    /// </summary>
    private async Task LoadFacesAsync()
    {
        int token = Interlocked.Increment(ref _facesToken);
        IReadOnlyList<PreviewTile> tiles = Tiles;
        if (!ShowFaces || tiles.Count == 0)
            return;

        IReadOnlyDictionary<long, IReadOnlyList<FaceBoxViewModel>>? faces = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session =>
            {
                Catalog catalog = session.Db.Catalog;
                Dictionary<long, string> names = catalog.GetPeople()
                    .ToDictionary(person => person.Id, person => person.Name);
                var map = new Dictionary<long, IReadOnlyList<FaceBoxViewModel>>(tiles.Count);
                foreach (PreviewTile tile in tiles)
                {
                    int rotation = catalog.GetPhoto(tile.PhotoId)?.UserRotation ?? 0;
                    var boxes = new List<FaceBoxViewModel>();
                    foreach (Face face in catalog.GetFacesForPhoto(tile.PhotoId))
                    {
                        if (face.State == FaceState.Ignored)
                            continue;
                        boxes.Add(new FaceBoxViewModel(face, ResolveName(names, face.PersonId),
                            ResolveName(names, face.SuggestedPersonId), rotation));
                    }

                    map[tile.PhotoId] = boxes;
                }

                return (IReadOnlyDictionary<long, IReadOnlyList<FaceBoxViewModel>>)map;
            })).ConfigureAwait(true);

        if (faces is null || !ShowFaces || token != Volatile.Read(ref _facesToken))
            return;

        RunOnUi(() =>
        {
            if (token != Volatile.Read(ref _facesToken))
                return;

            foreach (PreviewTile tile in Tiles)
                tile.Faces = faces.TryGetValue(tile.PhotoId, out IReadOnlyList<FaceBoxViewModel>? boxes)
                    ? boxes
                    : Array.Empty<FaceBoxViewModel>();
        });
    }

    private static string? ResolveName(IReadOnlyDictionary<long, string> names, long? personId) =>
        personId is long id && names.TryGetValue(id, out string? name) ? name : null;

    /// <summary>
    /// Si cambió alguna foto mostrada, relee su fecha efectiva y actualiza solo la cabecera: el
    /// mosaico y las imágenes se quedan como están.
    /// </summary>
    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids)
    {
        if (_disposed || _services.Session is null)
            return;

        // El aviso puede llegar de un hilo de fondo (escaneo): _shown solo se toca en el de interfaz.
        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnPhotosChanged(sender, ids));
            return;
        }

        var changed = new HashSet<long>(ids);
        if (_shown.Count == 0 || !_shown.Any(item => changed.Contains(item.PhotoId)))
            return;

        int version = Interlocked.Increment(ref _headerVersion);
        _pendingHeader = RefreshHeaderAsync(version);
        BackgroundTask.Run(_pendingHeader, _services, "No puedo actualizar la vista previa",
            "La fecha de la vista previa no se ha podido actualizar");
    }

    private async Task RefreshHeaderAsync(int version)
    {
        PreviewItem[] current = _shown.ToArray();
        long[] ids = current.Select(item => item.PhotoId).ToArray();
        IReadOnlyDictionary<long, string?>? taken = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => session.Db.Catalog.GetTakenByIds(ids))).ConfigureAwait(true);
        if (taken is null || _disposed || version != Volatile.Read(ref _headerVersion))
            return;

        PreviewItem[] updated = current.Select(item => item with
        {
            DateText = EffectiveDate.Resolve(taken.GetValueOrDefault(item.PhotoId), item.FolderRelPath)?.ToText(Spanish),
        }).ToArray();
        _shown.Clear();
        _shown.AddRange(updated);
        SetHeader(updated);
    }

    /// <summary>Vacía la vista previa (sin selección).</summary>
    public void Clear()
    {
        CommitFaceLabelOnLeave();
        CancelFaceLabel();
        CancelPending();
        Interlocked.Increment(ref _facesToken);
        Interlocked.Increment(ref _headerVersion);
        _shown.Clear();
        Total = 0;
        Tiles = Array.Empty<PreviewTile>();
        Title = "Vista previa";
        HeaderDate = null;
        FolderRelPath = null;
        FolderName = null;
        HeaderToolTip = Title;
        IsEmpty = true;
        IsBusy = false;
        _imagesStarted = false;
        _forceLoad = true;
        _arrangement = default;
        _loadedEdge = 0;
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(IsMultiple));
        OnPropertyChanged(nameof(AutomationName));
    }

    /// <summary>Fecha común a todas las fotos, o null si alguna difiere o no se conoce (§14.5).</summary>
    private static string? SharedDate(IReadOnlyList<PreviewItem> photos)
    {
        string? date = photos[0].DateText;
        if (string.IsNullOrEmpty(date))
            return null;

        for (int index = 1; index < photos.Count; index++)
        {
            if (!string.Equals(photos[index].DateText, date, StringComparison.Ordinal))
                return null;
        }

        return date;
    }

    /// <summary>Carpeta común a todas las fotos, o null si alguna está en otra o no se conoce.</summary>
    private static string? SharedFolder(IReadOnlyList<PreviewItem> photos)
    {
        string? folder = photos[0].FolderRelPath;
        if (string.IsNullOrEmpty(folder))
            return null;

        for (int index = 1; index < photos.Count; index++)
        {
            if (!string.Equals(photos[index].FolderRelPath, folder, StringComparison.Ordinal))
                return null;
        }

        return folder;
    }

    /// <summary>Fija el tamaño del lienzo (sin el relleno) y recoloca el mosaico.</summary>
    public void SetCanvasSize(double width, double height)
    {
        _canvasWidth = Math.Max(0, width);
        _canvasHeight = Math.Max(0, height);
        Layout();
    }

    /// <summary>Coloca las celdas y decide si hay que volver a decodificar (docs/DISENO.md §8.2.5).</summary>
    private void Layout()
    {
        if (Tiles.Count == 0)
            return;

        MosaicArrangement arrangement = MosaicLayout.Choose(
            Tiles.Count, _canvasWidth, _canvasHeight,
            MosaicLayout.DefaultGap, MosaicLayout.DefaultReferenceAspect, MosaicMax);
        MosaicArrangement previous = _arrangement;
        _arrangement = arrangement;

        for (int index = 0; index < Tiles.Count; index++)
        {
            Rect cell = MosaicLayout.CellBounds(arrangement, index, _canvasWidth, _canvasHeight);
            PreviewTile tile = Tiles[index];
            tile.X = cell.X;
            tile.Y = cell.Y;
            tile.Width = cell.Width;
            tile.Height = cell.Height;
        }

        int edge = TargetEdge(arrangement);
        bool needsLoad = _forceLoad
            || !_imagesStarted
            || previous != arrangement
            || edge > _loadedEdge * 1.25;
        if (needsLoad && edge > 0)
        {
            _forceLoad = false;
            Reload(edge, arrangement);
        }
    }

    /// <summary>Lado largo al que decodificar la imagen mayor del reparto, en píxeles reales.</summary>
    private int TargetEdge(MosaicArrangement arrangement)
    {
        if (arrangement.IsEmpty || _canvasWidth <= 0 || _canvasHeight <= 0)
            return 0;

        double cellWidth = (_canvasWidth - (arrangement.Columns - 1) * MosaicLayout.DefaultGap) / arrangement.Columns;
        double cellHeight = (_canvasHeight - (arrangement.Rows - 1) * MosaicLayout.DefaultGap) / arrangement.Rows;
        double longest = Math.Max(cellWidth, cellHeight);
        return (int)Math.Ceiling(longest * Math.Max(1, PixelsPerDip));
    }

    private void Reload(int edge, MosaicArrangement arrangement)
    {
        CancelPending();
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loadedEdge = edge;
        _imagesStarted = true;
        IsBusy = false;

        // Entregadas una a una: cada celda arranca su carga y el mosaico se rellena según llegan.
        foreach (PreviewTile tile in Tiles)
            _ = LoadTileAsync(tile, edge, token);

        _ = ShowBusyAfterDelayAsync(token);
    }

    private async Task LoadTileAsync(PreviewTile tile, int targetPixels, CancellationToken token)
    {
        try
        {
            // Primero la miniatura de la caché, al instante, antes de la espera de asentamiento.
            BitmapSource? thumbnail = TryThumbnail(tile.PhotoId);
            if (thumbnail is not null && !token.IsCancellationRequested)
                ApplyImage(tile, thumbnail, sharp: false);

            // Si la celda cabe en la caché y ya hay miniatura, no se decodifica nada (§8.2.5).
            bool needsDecode = DecodeHook is not null || thumbnail is null || targetPixels > ThumbnailMaxEdge;
            if (!needsDecode)
                return;

            TimeSpan settle = SettleDelayOverride ?? SettleDelay;
            if (settle > TimeSpan.Zero)
                await Task.Delay(settle, token).ConfigureAwait(false);

            if (DecodeHook is { } hook)
            {
                BitmapSource? image = await hook(tile, targetPixels, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                    return;
                if (image is null)
                    ApplyError(tile, PreviewErrorKind.Unreadable);
                else
                    ApplyImage(tile, image, sharp: true);
                return;
            }

            DecodeResult result = await Task.Run(() => LoadFromDisk(tile.PhotoId, targetPixels), token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
                return;

            if (result.Image is null)
            {
                // Si ya había miniatura se queda; si no, se anuncia el motivo (falta o ilegible).
                if (thumbnail is null)
                    ApplyError(tile, result.Missing ? PreviewErrorKind.Missing : PreviewErrorKind.Unreadable);
            }
            else
            {
                ApplyImage(tile, result.Image, sharp: true);
            }
        }
        catch (OperationCanceledException)
        {
            // La selección cambió antes de terminar; se descarta.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar la vista previa de la foto {tile.PhotoId}: {ex.Message}");
            if (!token.IsCancellationRequested)
                ApplyError(tile, PreviewErrorKind.Unreadable);
        }
        finally
        {
            if (!token.IsCancellationRequested)
                UpdateBusy();
        }
    }

    /// <summary>Pone la miniatura o la imagen nítida.</summary>
    private void ApplyImage(PreviewTile tile, BitmapSource image, bool sharp) => RunOnUi(() =>
    {
        if (sharp)
        {
            tile.Image = image;
            tile.IsSharp = true;
        }
        else
        {
            tile.Thumbnail = image;
        }

        tile.ErrorKind = PreviewErrorKind.None;
    });

    private void ApplyError(PreviewTile tile, PreviewErrorKind kind) =>
        RunOnUi(() => tile.ErrorKind = kind);

    /// <summary>Retira el indicador cuando todas las celdas tienen imagen o error.</summary>
    private void UpdateBusy()
    {
        void Update()
        {
            if (Tiles.Count == 0 || Tiles.All(tile => tile.HasImage || tile.HasError))
                IsBusy = false;
        }

        RunOnUi(Update);
    }

    /// <summary>Enciende el indicador solo si la carga sigue pendiente pasados 500 ms (§8.2.5).</summary>
    private async Task ShowBusyAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(BusyDelay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
            return;

        RunOnUi(() =>
        {
            if (!token.IsCancellationRequested && Tiles.Any(tile => !tile.HasImage && !tile.HasError))
                IsBusy = true;
        });
    }

    private void RunOnUi(Action action)
    {
        System.Windows.Threading.Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    private BitmapSource? TryThumbnail(long photoId)
    {
        if (ThumbnailHook is { } hook)
            return hook(photoId);

        try
        {
            return _services.Thumbs.TryGetCached(photoId);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Resultado de decodificar: la imagen, o el motivo por el que no está.</summary>
    private readonly record struct DecodeResult(BitmapSource? Image, bool Missing);

    private DecodeResult LoadFromDisk(long photoId, int targetPixels)
    {
        (string Path, int Rotation)? info = _services.TryWithDatabase(session =>
        {
            Photo? photo = session.Db.Catalog.GetPhoto(photoId);
            return photo is null || photo.Missing
                ? ((string Path, int Rotation)?)null
                : (RelPath.ToAbsolute(session.RootPath, photo.RelPath), photo.UserRotation);
        });
        if (info is not { } value)
            return new DecodeResult(null, Missing: true);

        try
        {
            return new DecodeResult(ImageLoader.Load(value.Path, targetPixels, value.Rotation), Missing: false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // El registro existe pero el fichero ya no está: se distingue de «no se puede mostrar».
            return new DecodeResult(null, Missing: true);
        }
    }

    private static string BuildTitle(int total) =>
        total > MosaicMax
            ? $"{total} fotos seleccionadas · se ven {MosaicMax}"
            : $"{total} fotos seleccionadas";

    private void CancelPending()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (_services.Session is null)
            return;

        try
        {
            _services.TryWithDatabase(session => session.Db.Catalog.SetSetting(_openKey, value ? "1" : "0"));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura el estado no persiste.
        }
    }

    private bool LoadIsOpen()
    {
        if (_services.Session is null)
            return _openByDefault;

        string? stored = _services.TryWithDatabase(session => session.Db.Catalog.GetSetting(_openKey));
        return stored is null ? _openByDefault : string.Equals(stored, "1", StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        // Al descargar la pantalla con la caja abierta se aplica el criterio del clic fuera.
        CommitFaceLabelOnLeave();
        _disposed = true;
        _services.ShowFaces.Changed -= OnSharedShowFacesChanged;
        _services.PhotosChanged -= OnPhotosChanged;
        CancelPending();
    }
}
