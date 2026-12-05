using Argos.Core.Queries;

namespace Argos.App.Shell;

/// <summary>Salto a la pantalla Carpetas con un filtro ya montado y, si procede, una foto señalada.</summary>
public sealed record BrowserNavigation
{
    /// <summary>Filtro que deben representar los chips de la pantalla Carpetas.</summary>
    public PhotoFilter Filter { get; init; } = new();

    /// <summary>Foto que debe quedar seleccionada y con el foco, o null.</summary>
    public long? SelectPhotoId { get; init; }

    /// <summary>Abre la vista previa de la foto seleccionada al entrar (entrevista, tarea 35).</summary>
    public bool OpenPreview { get; init; }
}

/// <summary>Salto a la pantalla Caras, opcionalmente centrado en una persona y con el panel de análisis abierto.</summary>
public sealed record FacesNavigation
{
    /// <summary>Persona cuyas sugerencias se quieren revisar, o null.</summary>
    public long? PersonId { get; init; }

    /// <summary>Abrir el panel de análisis al entrar.</summary>
    public bool OpenAnalysis { get; init; }

    /// <summary>Carpeta del análisis (relativa); null = toda la colección.</summary>
    public string? AnalysisScope { get; init; }
}

/// <summary>Petición de abrir el visor.</summary>
public sealed record ViewerNavigation(IReadOnlyList<long> PhotoIds, int StartIndex, long? HighlightFaceId);

/// <summary>
/// Salto a la pantalla Notas de audio: una nota concreta abierta en un segmento, o la lista
/// filtrada por texto o por las pendientes de transcribir.
/// </summary>
public sealed record AudioNotesNavigation
{
    /// <summary>Nota que debe quedar seleccionada, o null.</summary>
    public long? RecordingId { get; init; }

    /// <summary>Foto de la nota, para cargarla en el reproductor, o null.</summary>
    public long? PhotoId { get; init; }

    /// <summary>Posición del segmento encontrado, en milisegundos, o null.</summary>
    public int? StartMs { get; init; }

    /// <summary>Texto por el que filtrar la lista, o null.</summary>
    public string? Text { get; init; }

    /// <summary>Solo las notas pendientes de transcribir.</summary>
    public bool PendingOnly { get; init; }
}

/// <summary>
/// Estado de navegación compartido entre los módulos <c>app-*</c>: peticiones pendientes para las
/// pantallas y avisos de apertura de ventanas. La ventana principal es quien las ejecuta; el
/// <see cref="ShellViewModel"/> cambia de pantalla. Así ningún módulo abre ventanas de otro.
/// </summary>
public sealed class NavigationService
{
    private BrowserNavigation? _pendingBrowser;
    private FacesNavigation? _pendingFaces;
    private AudioNotesNavigation? _pendingAudioNotes;
    private string? _pendingNegativesRoll;

    /// <summary>Pide cambiar de pantalla; lo escucha el <see cref="ShellViewModel"/>.</summary>
    public event EventHandler<Screen>? ScreenRequested;

    /// <summary>Pide abrir el visor; lo escucha la ventana principal.</summary>
    public event EventHandler<ViewerNavigation>? ViewerRequested;

    /// <summary>Pide la pantalla Carpetas con el filtro indicado.</summary>
    public void ToBrowser(BrowserNavigation request)
    {
        _pendingBrowser = request ?? throw new ArgumentNullException(nameof(request));
        ScreenRequested?.Invoke(this, Screen.Browser);
    }

    /// <summary>Pide la pantalla Negativos con la ficha de un carrete abierta.</summary>
    public void ToNegatives(string rollId)
    {
        if (string.IsNullOrWhiteSpace(rollId))
            return;
        _pendingNegativesRoll = rollId;
        ScreenRequested?.Invoke(this, Screen.Negatives);
    }

    /// <summary>Pide la pantalla Caras, opcionalmente centrada en una persona.</summary>
    public void ToFaces(FacesNavigation request)
    {
        _pendingFaces = request ?? throw new ArgumentNullException(nameof(request));
        ScreenRequested?.Invoke(this, Screen.Faces);
    }

    /// <summary>Pide la pantalla Notas de audio, con una nota o un filtro.</summary>
    public void ToAudioNotes(AudioNotesNavigation request)
    {
        _pendingAudioNotes = request ?? throw new ArgumentNullException(nameof(request));
        ScreenRequested?.Invoke(this, Screen.AudioNotes);
    }

    /// <summary>Pide abrir el visor.</summary>
    public void OpenViewer(ViewerNavigation request)
    {
        if (request is null || request.PhotoIds.Count == 0)
            return;

        ViewerRequested?.Invoke(this, request);
    }

    /// <summary>Hay una petición pendiente para Carpetas sin consumir.</summary>
    public bool HasPendingBrowser => _pendingBrowser is not null;

    /// <summary>Hay una petición pendiente para Caras sin consumir.</summary>
    public bool HasPendingFaces => _pendingFaces is not null;

    /// <summary>Hay una petición pendiente para Notas de audio sin consumir.</summary>
    public bool HasPendingAudioNotes => _pendingAudioNotes is not null;

    /// <summary>Consume la ficha de carrete pendiente para Negativos, o null si no hay ninguna.</summary>
    public string? TakePendingNegativesRoll()
    {
        string? rollId = _pendingNegativesRoll;
        _pendingNegativesRoll = null;
        return rollId;
    }

    /// <summary>Consume la petición pendiente para Notas de audio, o null si no hay ninguna.</summary>
    public AudioNotesNavigation? TakePendingAudioNotes()
    {
        AudioNotesNavigation? request = _pendingAudioNotes;
        _pendingAudioNotes = null;
        return request;
    }

    /// <summary>Consume la petición pendiente para Carpetas, o null si no hay ninguna.</summary>
    public BrowserNavigation? TakePendingBrowser()
    {
        BrowserNavigation? request = _pendingBrowser;
        _pendingBrowser = null;
        return request;
    }

    /// <summary>Consume la petición pendiente para Caras, o null si no hay ninguna.</summary>
    public FacesNavigation? TakePendingFaces()
    {
        FacesNavigation? request = _pendingFaces;
        _pendingFaces = null;
        return request;
    }
}
