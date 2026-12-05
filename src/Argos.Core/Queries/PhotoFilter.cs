using System.Text.Json;
using System.Text.Json.Serialization;
using Argos.Core.Model;

namespace Argos.Core.Queries;

/// <summary>Cómo combinar varias personas: todas (Y) o cualquiera (O).</summary>
public enum PeopleMode { All, Any }

/// <summary>Filtro combinado de navegación. Los campos a null o vacíos no filtran.</summary>
public sealed record PhotoFilter
{
    /// <summary>Carpeta relativa; null o vacío = toda la colección.</summary>
    public string? FolderRelPath { get; init; }

    /// <summary>
    /// Varias carpetas seleccionadas a la vez (selección múltiple del árbol, tarea 31). Si no está
    /// vacía manda sobre <see cref="FolderRelPath"/>; una foto de cualquiera de ellas cumple el
    /// filtro, sin duplicados aunque una carpeta contenga a otra.
    /// </summary>
    public IReadOnlyList<string> FolderRelPaths { get; init; } = [];

    /// <summary>Incluir las subcarpetas de <see cref="FolderRelPath"/> o de cada carpeta de <see cref="FolderRelPaths"/>.</summary>
    public bool IncludeSubfolders { get; init; } = true;

    /// <summary>
    /// Carpetas de primer nivel de los carretes con la película o la cámara buscada (tarea 26). Se
    /// combinan con OR entre ellas y con AND con el resto del filtro; sus subcarpetas van siempre.
    /// </summary>
    public IReadOnlyList<string> RollFolders { get; init; } = [];

    /// <summary>Texto del chip del filtro por carrete; solo para mostrar, no filtra.</summary>
    public string? RollLabel { get; init; }

    /// <summary>Personas a exigir, según <see cref="PeopleMode"/>.</summary>
    public IReadOnlyList<long> PersonIds { get; init; } = [];

    /// <summary>Modo de combinación de personas.</summary>
    public PeopleMode PeopleMode { get; init; } = PeopleMode.All;

    /// <summary>Estrellas mínimas (1..5) o null.</summary>
    public int? MinRating { get; init; }

    /// <summary>Decisiones aceptadas; vacío = cualquiera.</summary>
    public IReadOnlyList<Pick> Picks { get; init; } = [];

    /// <summary>Colores aceptados; vacío = cualquiera.</summary>
    public IReadOnlyList<ColorLabel> Colors { get; init; } = [];

    /// <summary>Año inicial (por fecha de foto o de carpeta) o null.</summary>
    public int? YearFrom { get; init; }

    /// <summary>Año final (por fecha de foto o de carpeta) o null.</summary>
    public int? YearTo { get; init; }

    /// <summary>Lugar a exigir, incluidos sus hijos; null = cualquiera.</summary>
    public long? PlaceId { get; init; }

    /// <summary>true exige fotos sin fecha (ni EXIF ni de carpeta); false no filtra.</summary>
    public bool Undated { get; init; }

    /// <summary>true exige caras sin confirmar; false las prohíbe; null no filtra.</summary>
    public bool? HasUnnamedFaces { get; init; }

    /// <summary>true exige nota de texto; false la prohíbe; null no filtra.</summary>
    public bool? HasNote { get; init; }

    /// <summary>true exige grabación de audio; false la prohíbe; null no filtra.</summary>
    public bool? HasAudio { get; init; }

    /// <summary>Texto a buscar (sin distinguir mayúsculas ni tildes); null o vacío no filtra.</summary>
    public string? Text { get; init; }

    /// <summary>Restringe y ordena el resultado de una búsqueda por contenido; null no filtra.</summary>
    public IReadOnlyList<long>? RestrictToPhotoIds { get; init; }

    /// <summary>Incluir fotos marcadas como ausentes.</summary>
    public bool IncludeMissing { get; init; }

    /// <summary>Indica si el filtro no impone ninguna condición.</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrEmpty(FolderRelPath) &&
        FolderRelPaths.Count == 0 &&
        RollFolders.Count == 0 &&
        PersonIds.Count == 0 &&
        MinRating is null &&
        Picks.Count == 0 &&
        Colors.Count == 0 &&
        YearFrom is null &&
        YearTo is null &&
        PlaceId is null &&
        !Undated &&
        HasUnnamedFaces is null &&
        HasNote is null &&
        HasAudio is null &&
        string.IsNullOrWhiteSpace(Text) &&
        RestrictToPhotoIds is null &&
        !IncludeMissing;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    /// <summary>Serializa el filtro a JSON para guardarlo como filtro guardado.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Reconstruye un filtro guardado; lanza <see cref="FormatException"/> si el JSON no es válido.</summary>
    public static PhotoFilter FromJson(string json)
    {
        if (json is null)
            throw new FormatException("El filtro guardado no es válido: el JSON es null.");

        try
        {
            return JsonSerializer.Deserialize<PhotoFilter>(json, JsonOptions)
                ?? throw new FormatException("El filtro guardado no es válido: el texto está vacío.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"El filtro guardado no es válido: {ex.Message}", ex);
        }
    }
}
