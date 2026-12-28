using Argos.Core.Queries;

namespace Argos.App.Shell;

/// <summary>
/// Un paso de navegación, inmutable: la pantalla y lo necesario para restaurarla. En Carpetas
/// lleva el filtro (carpetas, filtros y búsqueda activos) y la foto seleccionada; en Personas, la
/// ficha abierta; en Línea temporal, el periodo elegido.
/// </summary>
public sealed record NavigationState
{
    /// <summary>Pantalla del paso.</summary>
    public required Screen Screen { get; init; }

    /// <summary>En Carpetas: filtros y búsqueda activos, con la carpeta o toda la colección.</summary>
    public PhotoFilter? Filter { get; init; }

    /// <summary>En Carpetas: foto seleccionada, o null.</summary>
    public long? PhotoId { get; init; }

    /// <summary>En Personas: ficha abierta, o null si se ve la rejilla.</summary>
    public long? PersonId { get; init; }

    /// <summary>En Notas de audio: texto de la caja de búsqueda.</summary>
    public string? AudioNotesText { get; init; }

    /// <summary>En Notas de audio: nota seleccionada, o null.</summary>
    public long? AudioNotesRecordingId { get; init; }

    /// <summary>En Línea temporal: están elegidas todas las fotos con fecha.</summary>
    public bool AllYears { get; init; }

    /// <summary>En Línea temporal: año elegido, o null.</summary>
    public int? Year { get; init; }

    /// <summary>En Línea temporal: década elegida, o null.</summary>
    public int? Decade { get; init; }

    /// <summary>En Línea temporal: están elegidas las fotos sin fecha.</summary>
    public bool Undated { get; init; }

    /// <summary>En Mapa: latitud del centro de la vista.</summary>
    public double? MapLat { get; init; }

    /// <summary>En Mapa: longitud del centro de la vista.</summary>
    public double? MapLon { get; init; }

    /// <summary>En Mapa: zoom de la vista.</summary>
    public double? MapZoom { get; init; }

    /// <summary>En Mapa: grupo elegido, o null si la rejilla enseña la zona visible.</summary>
    public long? MapClusterId { get; init; }

    /// <summary>En Mapa: fotos del grupo elegido, para reconstruirlo sin el índice anterior.</summary>
    public IReadOnlyList<long>? MapClusterPhotoIds { get; init; }

    /// <summary>Filtros activos en la pantalla del paso (Mapa los aplica al índice).</summary>
    public PhotoFilter? MapFilter { get; init; }

    // PhotoFilter compara sus listas por referencia, así que la igualdad por contenido del filtro
    // (clave para no apilar pasos idénticos) se resuelve comparando su forma serializada.
    private string FilterKey => Filter?.ToJson() ?? string.Empty;

    private string MapFilterKey => MapFilter?.ToJson() ?? string.Empty;

    /// <inheritdoc />
    public bool Equals(NavigationState? other) =>
        other is not null &&
        Screen == other.Screen &&
        PhotoId == other.PhotoId &&
        PersonId == other.PersonId &&
        string.Equals(AudioNotesText, other.AudioNotesText, StringComparison.Ordinal) &&
        AudioNotesRecordingId == other.AudioNotesRecordingId &&
        AllYears == other.AllYears &&
        Year == other.Year &&
        Decade == other.Decade &&
        Undated == other.Undated &&
        MapLat == other.MapLat &&
        MapLon == other.MapLon &&
        MapZoom == other.MapZoom &&
        MapClusterId == other.MapClusterId &&
        SameIds(MapClusterPhotoIds, other.MapClusterPhotoIds) &&
        string.Equals(FilterKey, other.FilterKey, StringComparison.Ordinal) &&
        string.Equals(MapFilterKey, other.MapFilterKey, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Screen, PhotoId, PersonId,
        HashCode.Combine(AudioNotesText, AudioNotesRecordingId, AllYears, Year, Decade),
        Undated, HashCode.Combine(MapLat, MapLon, MapZoom, MapClusterId, FilterKey, MapFilterKey));

    private static bool SameIds(IReadOnlyList<long>? left, IReadOnlyList<long>? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null || left.Count != right.Count)
            return false;

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
                return false;
        }

        return true;
    }
}

/// <summary>
/// Historial de navegación con Atrás y Adelante, como el de un navegador web: apila pasos, permite
/// retroceder y avanzar, y al apilar desde un punto intermedio corta la rama de Adelante.
/// </summary>
public sealed class NavigationHistory
{
    /// <summary>Tope por defecto de pasos guardados si los ajustes no dicen otra cosa.</summary>
    public const int DefaultCapacity = 500;

    private readonly List<NavigationState> _entries = new();
    private int _index = -1;

    /// <summary>Crea el historial con el tope de pasos indicado (por defecto, <see cref="DefaultCapacity"/>).</summary>
    /// <exception cref="ArgumentOutOfRangeException">Si el tope es menor que 1.</exception>
    public NavigationHistory(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "El tope del historial debe ser al menos 1.");

        Capacity = capacity;
    }

    /// <summary>Tope de pasos guardados; al superarlo se descarta el más antiguo.</summary>
    public int Capacity { get; }

    /// <summary>Se dispara al cambiar el historial (apilar, sustituir, retroceder, avanzar o vaciar).</summary>
    public event EventHandler? Changed;

    /// <summary>Paso actual, o null si el historial está vacío.</summary>
    public NavigationState? Current => _index >= 0 && _index < _entries.Count ? _entries[_index] : null;

    /// <summary>Se puede retroceder a un paso anterior.</summary>
    public bool CanGoBack => _index > 0;

    /// <summary>Se puede avanzar a un paso posterior.</summary>
    public bool CanGoForward => _index >= 0 && _index < _entries.Count - 1;

    /// <summary>Pasos guardados; lo usan las pruebas.</summary>
    internal int Count => _entries.Count;

    /// <summary>Apila un paso. Si es igual al actual no lo apila; corta siempre la rama de Adelante.</summary>
    public void Push(NavigationState state)
    {
        if (state is null)
            throw new ArgumentNullException(nameof(state));

        if (Current is { } current && current == state)
            return;

        if (_index < _entries.Count - 1)
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);

        _entries.Add(state);
        if (_entries.Count > Capacity)
            _entries.RemoveAt(0);

        _index = _entries.Count - 1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Sustituye el paso actual por otro (p. ej. al cambiar la foto seleccionada) sin apilar ni
    /// cortar la rama de Adelante. Si no hay historial o es idéntico, no hace nada.
    /// </summary>
    public void ReplaceCurrent(NavigationState state)
    {
        if (state is null)
            throw new ArgumentNullException(nameof(state));

        if (_index < 0 || _entries[_index] == state)
            return;

        _entries[_index] = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Retrocede un paso y devuelve el estado al que se vuelve.</summary>
    /// <exception cref="InvalidOperationException">Si ya se está en el paso más antiguo.</exception>
    public NavigationState GoBack()
    {
        if (!CanGoBack)
            throw new InvalidOperationException("No hay pasos anteriores en el historial.");

        _index--;
        Changed?.Invoke(this, EventArgs.Empty);
        return _entries[_index];
    }

    /// <summary>Avanza un paso y devuelve el estado al que se vuelve.</summary>
    /// <exception cref="InvalidOperationException">Si ya se está en el paso más reciente.</exception>
    public NavigationState GoForward()
    {
        if (!CanGoForward)
            throw new InvalidOperationException("No hay pasos posteriores en el historial.");

        _index++;
        Changed?.Invoke(this, EventArgs.Empty);
        return _entries[_index];
    }

    /// <summary>Vacía el historial; se usa al cambiar de colección.</summary>
    public void Clear()
    {
        if (_entries.Count == 0 && _index < 0)
            return;

        _entries.Clear();
        _index = -1;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
