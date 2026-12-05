using System.Text.Json.Serialization;

namespace Argos.Core.Settings;

/// <summary>Tema visual elegido por el usuario.</summary>
public enum ThemeChoice { Light, Dark, System }

/// <summary>Colección de fotos registrada en los ajustes de usuario.</summary>
public sealed record CollectionEntry(string Path, string Name, DateTime LastOpenedUtc)
{
    /// <summary>
    /// El nombre local es más nuevo que el guardado en la colección y aún no se ha podido escribir
    /// (renombrado con la carpeta en solo lectura o bloqueada por otro equipo). Se reintenta al abrirla.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NamePendingWrite { get; init; }

    /// <summary>La colección se abre en solo lectura en este ordenador (ajuste local, no de la colección).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReadOnly { get; init; }

    /// <summary>Ventana y divisores recordados para esta colección (tarea 117).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CollectionView? View { get; init; }

    /// <summary>Ruta relativa de la última foto vista en esta colección (tarea 117).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastPhotoRelPath { get; init; }
}

/// <summary>Estado de vista recordado para una colección: la ventana y el tamaño de sus divisores.</summary>
public sealed record CollectionView
{
    /// <summary>Posición, tamaño y estado maximizado de la ventana.</summary>
    public WindowPlacement? Window { get; init; }

    /// <summary>Tamaño de cada divisor por la clave de ajuste que usa su pantalla.</summary>
    public IReadOnlyDictionary<string, double> Dividers { get; init; } = new Dictionary<string, double>();
}

/// <summary>
/// Radio de la precarga de teselas del mapa hasta un zoom. El radio encoge al acercar para que el
/// número de teselas no se multiplique por cuatro en cada nivel.
/// </summary>
public sealed record MapPrefetchBand(int MaxZoom, double RadiusMeters)
{
    /// <summary>
    /// Valores por defecto: la zona entera (50 km) hasta el zoom 8, 10 km hasta el 12, 2 km hasta
    /// el 15 y 400 m por encima, hasta el zoom máximo del mapa (19).
    /// </summary>
    public static IReadOnlyList<MapPrefetchBand> Defaults { get; } =
    [
        new(8, 50_000),
        new(12, 10_000),
        new(15, 2_000),
        new(18, 400),
        new(19, 400),
    ];
}

/// <summary>Ajustes de usuario de Argos, persistidos en settings.json.</summary>
public sealed record AppSettings
{
    public IReadOnlyList<CollectionEntry> Collections { get; init; } = [];
    public string? LastCollectionPath { get; init; }
    public ThemeChoice Theme { get; init; } = ThemeChoice.Dark;
    public bool OrganizeMode { get; init; } = true;               // muestra herramientas de organización
    public bool AutoDetectFaces { get; init; } = true;            // busca caras al añadir fotos (tarea 111)
    public bool RememberLayoutPerCollection { get; init; } = true; // ventana y divisores por colección (tarea 117)
    public bool ReopenLastPhotoPerCollection { get; init; } = true; // última foto vista al reabrir (tarea 117)
    public bool PlayAudioWhenOpeningPhoto { get; init; }          // reproducir la primera nota al abrir una foto (tarea 129)
    public string? ExternalEditorPath { get; init; }              // null = abrir con la aplicación predeterminada de Windows
    public string? EnginePath { get; init; }                      // null = argos-engine.exe junto a Argos.exe
    public string? ModelsPath { get; init; }                      // null = carpeta models junto a Argos.exe
    public string? ExifToolPath { get; init; }                    // null = buscar junto a Argos.exe, digiKam o PATH
    public int MapTileCacheMb { get; init; } = 500;               // tope de la caché de teselas del mapa, en MiB
    public IReadOnlyList<MapPrefetchBand> MapPrefetchBands { get; init; } = MapPrefetchBand.Defaults;
    public int MapPrefetchRequestsPerSecond { get; init; } = 4;   // ritmo de la precarga, una conexión
    public double ThumbnailSize { get; init; } = 180;             // lado de celda en px lógicos, 96..400
    public int ErrorDialogWindowSeconds { get; init; } = 30;      // ventana de silencio de errores repetidos
    public int NavigationHistoryCapacity { get; init; } = 500;    // pasos guardados por el historial de navegación
    public TranscriberSettings Transcriber { get; init; } = new(); // tarea 129
    public WindowPlacement? Window { get; init; }
}

/// <summary>Posición y tamaño de la ventana principal.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);
