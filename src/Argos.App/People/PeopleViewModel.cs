using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Media.Imaging;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.People;

/// <summary>Orden de la rejilla de Personas (docs/DISENO.md §8.4).</summary>
public enum PeopleOrder
{
    /// <summary>Más fotos primero (por defecto).</summary>
    MostPhotos,

    /// <summary>Por nombre, en orden natural.</summary>
    Name,

    /// <summary>Por año de nacimiento o primer año con fotos.</summary>
    FirstYear,
}

/// <summary>
/// Rejilla de Personas: tarjetas de retrato, búsqueda por nombre y orden. La ficha de una persona
/// la abre la vista a partir de <see cref="OpenRequested"/>.
/// </summary>
public partial class PeopleViewModel : ObservableObject, INavigationStateSource, IDisposable
{
    private static readonly CultureInfo Spanish = new("es-ES");

    private readonly AppServices _services;
    private List<PersonCard> _all = new();
    private int _reloadVersion;
    private bool _disposed;
    private bool _photosDirty;
    private readonly PhotosChangedCoalescer _photosCoalescer = new();
    private Task _pendingReload = Task.CompletedTask;
    private Task _pendingPortrait = Task.CompletedTask;

    /// <summary>La pantalla está visible; oculta, solo marca los avisos como pendientes.</summary>
    internal bool IsActive { get; private set; } = System.Windows.Application.Current is null;

    /// <summary>Crea la rejilla sobre una colección abierta.</summary>
    public PeopleViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _services.PhotosChanged += OnPhotosChanged;
        // Con ventana, la vista recarga en segundo plano (ReloadAsync); sin ella (pruebas) se lee aquí.
        if (System.Windows.Application.Current is null)
            Reload();
    }

    /// <summary>Espera a la recarga en curso; lo usan las pruebas.</summary>
    internal Task WaitForRefreshAsync() => _pendingReload;

    /// <summary>Espera a la carga del retrato en curso; lo usan las pruebas.</summary>
    internal Task WaitForPortraitAsync() => _pendingPortrait;

    /// <summary>La vista avisa de que la pantalla se muestra u oculta.</summary>
    internal void SetActive(bool active)
    {
        IsActive = active;
        if (active && _photosDirty)
            StartPhotosReload();
    }

    /// <summary>Suelta el aviso compartido al descargar la vista.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Interlocked.Increment(ref _reloadVersion);
        _services.PhotosChanged -= OnPhotosChanged;
        _photosCoalescer.Dispose();
    }

    /// <summary>Tarjetas visibles según la búsqueda y el orden actuales.</summary>
    public IReadOnlyList<PersonCard> People { get; private set; } = Array.Empty<PersonCard>();

    /// <summary>Fichas de la rejilla: «Caras sin nombre» delante y luego las personas.</summary>
    public IReadOnlyList<object> Tiles { get; private set; } = Array.Empty<object>();

    /// <summary>Texto de búsqueda: filtra por nombre sin tildes ni mayúsculas.</summary>
    [ObservableProperty]
    private string query = string.Empty;

    /// <summary>Orden de la rejilla.</summary>
    [ObservableProperty]
    private PeopleOrder order = PeopleOrder.MostPhotos;

    /// <summary>Número de caras detectadas sin nombre («N caras sin nombre»).</summary>
    public int UnnamedFaces { get; private set; }

    /// <summary>Texto de la tarjeta de caras sin nombre («12 caras sin nombre»).</summary>
    public string UnnamedFacesText => UnnamedFaces == 1 ? "1 cara sin nombre" : $"{UnnamedFaces} caras sin nombre";

    /// <summary>Nombre de la ficha «Caras sin nombre» (§8.4).</summary>
    public string UnnamedFacesName => "Caras sin nombre";

    /// <summary>Cifra de la ficha «Caras sin nombre» («6.000 caras»).</summary>
    public string UnnamedFacesCountText =>
        UnnamedFaces == 1 ? "1 cara" : $"{UnnamedFaces.ToString("N0", Spanish)} caras";

    /// <summary>Hay caras sin nombre y se puede organizar: se muestra la tarjeta que lleva a Caras.</summary>
    public bool ShowUnnamedFacesCard => CanEdit && UnnamedFaces > 0;

    /// <summary>No hay ninguna persona en la colección.</summary>
    public bool IsEmpty => _all.Count == 0;

    /// <summary>La búsqueda no encuentra a nadie.</summary>
    public bool HasNoMatches => _all.Count > 0 && People.Count == 0;

    /// <summary>Hay que mostrar el estado vacío (no hay personas o la búsqueda no casa).</summary>
    public bool ShowEmpty => IsEmpty || HasNoMatches;

    /// <summary>Título del estado vacío (docs/DISENO.md §8.4).</summary>
    public string EmptyTitle => HasNoMatches ? "Nadie se llama así" : "Todavía no hay personas";

    /// <summary>Texto del estado vacío.</summary>
    public string EmptyMessage => HasNoMatches
        ? "Prueba con otra parte del nombre."
        : "Cuando pongas nombre a las caras de las fotos, aparecerán aquí.";

    /// <summary>Modo organizar: muestra el botón de nueva persona.</summary>
    public bool OrganizeMode => _services.Settings.OrganizeMode;

    /// <summary>Se puede crear o editar (Modo organizar y colección con escritura).</summary>
    public bool CanEdit => OrganizeMode && !(_services.Session?.ReadOnly ?? true);

    /// <summary>Número total de personas («108 personas»).</summary>
    public string PeopleCountText => _all.Count == 1 ? "1 persona" : $"{_all.Count} personas";

    /// <summary>Texto del orden actual («Más fotos»).</summary>
    public string OrderText => Order switch
    {
        PeopleOrder.Name => "Nombre",
        PeopleOrder.FirstYear => "Año de nacimiento",
        _ => "Más fotos",
    };

    /// <summary>La vista abre la ficha de la persona.</summary>
    public event EventHandler<long>? OpenRequested;

    /// <summary>La vista cierra la ficha abierta (al volver a un paso sin ficha).</summary>
    public event EventHandler? CollapseRequested;

    /// <inheritdoc />
    public event EventHandler? NavigationChanged;

    /// <summary>Persona con la ficha abierta, o null si se ve la rejilla.</summary>
    public long? OpenPersonId { get; private set; }

    private PersonDetailViewModel? _detail;
    private NavigationState? _pendingDetailState;

    /// <summary>La ficha de persona se abrió o cerró: cambia si hay una foto a la que asociar.</summary>
    public event EventHandler? DetailChanged;

    /// <summary>
    /// La vista informa de la ficha abierta para capturar y restaurar su periodo y su foto. Los
    /// cambios de periodo o de filtro de la ficha apilan un paso; la foto elegida solo actualiza el
    /// paso actual, como en Carpetas.
    /// </summary>
    public void AttachDetail(PersonDetailViewModel? detail)
    {
        if (_detail is { } old)
        {
            old.NavigationChanged -= OnDetailNavigationChanged;
            old.Workspace.SelectionChanged -= OnDetailSelectionChanged;
        }

        _detail = detail;
        if (detail is not null)
        {
            detail.NavigationChanged += OnDetailNavigationChanged;
            detail.Workspace.SelectionChanged += OnDetailSelectionChanged;
        }

        DetailChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDetailNavigationChanged(object? sender, EventArgs e) =>
        NavigationChanged?.Invoke(this, EventArgs.Empty);

    private void OnDetailSelectionChanged(object? sender, EventArgs e)
    {
        if (_services.History.Current is { } current && current.Screen == Screen.People)
            _services.History.ReplaceCurrent(Capture());
    }

    /// <summary>Estado que la ficha debe restaurar nada más crearse (al ir Atrás o Adelante).</summary>
    public NavigationState? TakePendingDetailState()
    {
        NavigationState? state = _pendingDetailState;
        _pendingDetailState = null;
        return state;
    }

    /// <summary>
    /// La vista informa de la ficha abierta (id) o cerrada (null); apila un paso. Con
    /// <paramref name="notifyHistory"/> en false no avisa al historial (p. ej. al saltar a otra
    /// pantalla, donde ese cierre no es un paso propio).
    /// </summary>
    public void SetOpenPerson(long? personId, bool notifyHistory = true)
    {
        OpenPersonId = personId;
        if (notifyHistory)
            NavigationChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public NavigationState Capture()
    {
        var state = new NavigationState
        {
            Screen = Screen.People,
            PersonId = OpenPersonId,
        };
        return _detail is { } detail ? detail.Capture(state) : state;
    }

    /// <inheritdoc />
    public void Restore(NavigationState state)
    {
        if (state.PersonId is long personId)
        {
            OpenPersonId = personId;
            _pendingDetailState = state;
            OpenRequested?.Invoke(this, personId);
        }
        else
        {
            OpenPersonId = null;
            _pendingDetailState = null;
            CollapseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>La vista salta a la pestaña Carpetas con el chip de la persona.</summary>
    public event EventHandler<long>? ShowPhotosRequested;

    /// <summary>La vista salta a la pestaña Caras (modo organizar) con esta persona.</summary>
    public event EventHandler<long>? ReviewFacesRequested;

    /// <summary>Constructor de comandos: abre la ficha.</summary>
    [RelayCommand]
    private void Open(PersonCard card)
    {
        if (card is not null)
            OpenRequested?.Invoke(this, card.PersonId);
    }

    /// <summary>Comando: muestra las fotos de la persona en la pestaña Carpetas.</summary>
    [RelayCommand]
    private void ShowPhotos(PersonCard card)
    {
        if (card is not null)
            ShowPhotosRequested?.Invoke(this, card.PersonId);
    }

    /// <summary>Comando: pide un nombre y crea una persona nueva.</summary>
    [RelayCommand]
    private async Task NewPersonAsync()
    {
        if (!CanEdit || _services.Session is null)
            return;

        string? name = _services.Dialogs.Prompt("Nueva persona", "Nombre");
        if (string.IsNullOrWhiteSpace(name))
            return;

        bool written;
        try
        {
            written = await RunDatabaseAsync(session => session.Db.Catalog.CreatePerson(name.Trim())).ConfigureAwait(true);
        }
        catch (DuplicateNameException ex)
        {
            _services.Dialogs.ShowError("No puedo crear la persona", ex.Message);
            return;
        }
        catch (ReadOnlyCatalogException)
        {
            ReportReadOnly("crear la persona");
            return;
        }

        if (!written)
            return;

        _services.RaiseFacesChanged();
        await ReloadAsync().ConfigureAwait(true);
    }

    /// <summary>Comando del estado vacío: salta a la mesa de caras.</summary>
    [RelayCommand]
    private void ReviewFaces() => ReviewFacesRequested?.Invoke(this, 0);

    /// <summary>Reconstruye la rejilla leyendo la base (lo llama la vista al cambiar personas o caras).</summary>
    public void Reload() => Apply(Read());

    /// <summary>Igual que <see cref="Reload"/> pero fuera del hilo de interfaz.</summary>
    public Task ReloadAsync()
    {
        int version = Interlocked.Increment(ref _reloadVersion);
        return BackgroundTask.GuardAsync(
            async () =>
            {
                Snapshot snapshot = await Task.Run(Read).ConfigureAwait(true);
                if (_disposed || version != Volatile.Read(ref _reloadVersion))
                    return;
                Apply(snapshot);
            },
            _services, "No puedo mostrar las personas", "No he podido leer las personas de la colección");
    }

    /// <summary>
    /// Los años y recuentos de las tarjetas salen de las fotos: al cambiar una fecha o un dato, se
    /// relee la lista. El aviso puede llegar de un hilo de fondo.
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
                await ReloadAsync().ConfigureAwait(true);
            });
            _pendingReload = _photosCoalescer.Pending;
            BackgroundTask.Run(_pendingReload, _services, "No puedo actualizar las personas",
                "Las personas no se han podido actualizar con los datos nuevos");
        });

    private void StartPhotosReload()
    {
        _photosDirty = false;
        _pendingReload = ReloadAsync();
        BackgroundTask.Run(_pendingReload, _services, "No puedo actualizar las personas",
            "Las personas no se han podido actualizar con los datos nuevos");
    }

    /// <summary>Carga el retrato de una tarjeta si aún no lo tiene; lo llama la vista al mostrarla.</summary>
    public void LoadPortrait(PersonCard card)
    {
        if (card is null || card.CoverFaceId is not long faceId || card.Portrait is not null)
            return;

        ThumbnailLoader? loader = TryThumbs();
        if (loader is null)
            return;

        // Precargado en memoria: se asigna en el acto, sin salto al hilo de fondo.
        if (loader.TryGetCachedPortrait(faceId, card.CoverCrop) is { } cached)
        {
            card.Portrait = cached;
            return;
        }

        _pendingPortrait = LoadPortraitAsync(card, loader, faceId);
    }

    partial void OnQueryChanged(string value) => Rebuild();

    partial void OnOrderChanged(PeopleOrder value)
    {
        OnPropertyChanged(nameof(OrderText));
        Rebuild();
    }

    private static async Task LoadPortraitAsync(PersonCard card, ThumbnailLoader loader, long faceId)
    {
        try
        {
            BitmapSource? portrait = await Task.Run(() => loader.GetPortrait(faceId, card.CoverCrop))
                .ConfigureAwait(true);
            if (portrait is not null)
                card.Portrait = portrait;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar el retrato de la persona {card.PersonId}: {ex.Message}");
        }
    }

    private ThumbnailLoader? TryThumbs()
    {
        try
        {
            return _services.Session is null ? null : _services.Thumbs;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void ReportReadOnly(string action)
    {
        string reason = _services.Session?.ReadOnlyReason ?? "la colección está en solo lectura";
        _services.Dialogs.ShowError($"No puedo {action}",
            $"La colección no admite cambios ahora mismo ({reason}). " +
            "Vuelve a abrirla cuando puedas escribir en ella.");
    }

    private Task<bool> RunDatabaseAsync(Action<CollectionSession> action)
    {
        if (System.Windows.Application.Current is null)
            return Task.FromResult(_services.TryWithDatabase(action));

        return Task.Run(() => _services.TryWithDatabase(action));
    }

    private Snapshot Read()
    {
        Snapshot? snapshot = _services.TryWithDatabase(session =>
        {
            var stats = new PeopleStats(session.Db);
            List<PersonCard> cards = stats.All().Select(summary => new PersonCard(summary)).ToList();
            return new Snapshot(cards, stats.UnnamedFaceCount());
        });

        return snapshot ?? new Snapshot(new List<PersonCard>(), 0);
    }

    private void Apply(Snapshot snapshot)
    {
        _all = snapshot.Cards;
        UnnamedFaces = snapshot.UnnamedFaces;
        OnPropertyChanged(nameof(UnnamedFaces));
        OnPropertyChanged(nameof(UnnamedFacesText));
        OnPropertyChanged(nameof(UnnamedFacesName));
        OnPropertyChanged(nameof(UnnamedFacesCountText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(PeopleCountText));
        OnPropertyChanged(nameof(OrganizeMode));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(ShowUnnamedFacesCard));
        Rebuild();
        _services.SetScreenStatus(PeopleCountText);
    }

    private void Rebuild()
    {
        IEnumerable<PersonCard> items = _all;
        string text = Query?.Trim() ?? string.Empty;
        if (text.Length > 0)
            items = items.Where(card => Matches(card.Name, text));

        items = Order switch
        {
            PeopleOrder.Name => items
                .OrderBy(card => card.PhotoCount == 0)
                .ThenBy(card => card.Name, NaturalComparer.Instance),
            PeopleOrder.FirstYear => items
                .OrderBy(card => card.PhotoCount == 0)
                .ThenBy(card => card.FirstYear ?? int.MaxValue)
                .ThenBy(card => card.Name, NaturalComparer.Instance),
            _ => items
                .OrderByDescending(card => card.PhotoCount)
                .ThenBy(card => card.Name, NaturalComparer.Instance),
        };

        List<PersonCard> visible = items.ToList();
        People = visible;
        var tiles = new List<object>(visible.Count + 1);
        if (ShowUnnamedFacesCard)
            tiles.Add(new UnnamedFacesTile(UnnamedFacesName, UnnamedFacesCountText));
        tiles.AddRange(visible);
        Tiles = tiles;
        OnPropertyChanged(nameof(People));
        OnPropertyChanged(nameof(Tiles));
        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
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

    /// <summary>Estado recién leído de la base, listo para aplicar en el hilo de interfaz.</summary>
    private sealed record Snapshot(List<PersonCard> Cards, int UnnamedFaces);
}

/// <summary>Primera ficha de la rejilla de Personas: «Caras sin nombre» (docs/DISENO.md §8.4).</summary>
public sealed record UnnamedFacesTile(string Name, string CountText)
{
    /// <summary>Nombre accesible de la ficha.</summary>
    public string AccessibleName => $"{Name}, {CountText}";
}
