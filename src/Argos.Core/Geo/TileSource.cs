namespace Argos.Core.Geo;

/// <summary>Origen de las teselas del mapa.</summary>
/// <param name="Name">Nombre corto; también es la carpeta de caché.</param>
/// <param name="UrlTemplate">
/// Plantilla con <c>{z}</c>, <c>{x}</c>, <c>{y}</c> y, opcionales, <c>{s}</c> (subdominio) y
/// <c>{r}</c> (sufijo <c>@2x</c>). Sin <c>{r}</c> el origen no tiene teselas de alta densidad.
/// </param>
/// <param name="Subdomains">Subdominios entre los que reparte las descargas.</param>
/// <param name="MaxZoom">
/// Zoom máximo con datos; por encima se amplía la tesela de este zoom, salvo que haya
/// <paramref name="Detail"/>.
/// </param>
/// <param name="Attribution">Texto de atribución que debe verse en el mapa.</param>
/// <param name="Labels">Capa transparente de nombres que se pinta encima, o null.</param>
/// <param name="Detail">
/// Origen con más detalle para los zooms por encima de <paramref name="MaxZoom"/>, o null. Cuando
/// existe, sus teselas se recolorean con su propio <c>Recolor</c> (no con el del origen que lo
/// contiene) al decodificarlas.
/// </param>
/// <param name="Recolor">Recoloreado que se aplica a las teselas de este origen al decodificarlas.</param>
public sealed record TileSource(string Name, string UrlTemplate, IReadOnlyList<string> Subdomains, int MaxZoom,
    string Attribution, TileSource? Labels = null, TileSource? Detail = null,
    TileRecolor Recolor = TileRecolor.None)
{
    // Esri Canvas sin clave (tarea 70): CARTO pide clave desde 2026 y sin ella sirve teselas con
    // el aviso «API KEY REQUIRED». Esri tiene datos hasta el zoom 16; más cerca devuelve
    // «Map data not yet available».
    private const string EsriCanvas = "https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/";
    private const int EsriCanvasMaxZoom = 16;
    private const string EsriAttribution = "Esri, HERE, Garmin · © OpenStreetMap";

    // Tarea 73: por encima del zoom 16 la capa Canvas no tiene datos. World Street Map sí llega al
    // 19 con calles y nombres; se recolorea a gris para que combine con cada tema.
    private const string EsriStreet =
        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Street_Map/MapServer/tile/{z}/{y}/{x}";
    private const int EsriStreetMaxZoom = 19;
    private const string EsriStreetAttribution = "Esri, HERE, Garmin, USGS · © OpenStreetMap";

    // Donde World Street Map no tiene datos responde 200 image/jpeg con esta tesela de aviso
    // «Map data not yet available». TileStore la trata como fallo para que MapControl pida el padre.
    private const string EsriStreetWarningHash =
        "9eafd300d61393184a4abc1d458564cfd1cd9b6f9c4e9c74687045c0a0e5b858";

    private const string DarkDetailName = "esri-street-dark";
    private const string LightDetailName = "esri-street-light";

    /// <summary>Origen oscuro por defecto (Esri Dark Gray Canvas, con nombres encima).</summary>
    public static TileSource Dark { get; } = new(
        "esri-dark",
        EsriCanvas + "World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}",
        [],
        EsriCanvasMaxZoom,
        EsriAttribution,
        new TileSource("esri-dark-labels", EsriCanvas + "World_Dark_Gray_Reference/MapServer/tile/{z}/{y}/{x}",
            [], EsriCanvasMaxZoom, EsriAttribution),
        Street(DarkDetailName, TileRecolor.DarkCanvas));

    /// <summary>Origen claro por defecto (Esri Light Gray Canvas, con nombres encima).</summary>
    public static TileSource Light { get; } = new(
        "esri-light",
        EsriCanvas + "World_Light_Gray_Base/MapServer/tile/{z}/{y}/{x}",
        [],
        EsriCanvasMaxZoom,
        EsriAttribution,
        new TileSource("esri-light-labels", EsriCanvas + "World_Light_Gray_Reference/MapServer/tile/{z}/{y}/{x}",
            [], EsriCanvasMaxZoom, EsriAttribution),
        Street(LightDetailName, TileRecolor.LightCanvas));

    /// <summary>Carpetas de caché de orígenes retirados, que se borran al abrir el mapa.</summary>
    public static IReadOnlyList<string> RetiredCacheNames { get; } = ["carto-dark", "carto-light"];

    /// <summary>
    /// Huellas SHA-256 (hexadecimal) de teselas de aviso: <see cref="TileStore"/> las trata como
    /// fallo, no las guarda ni las devuelve. Vacía si el origen no sirve avisos.
    /// </summary>
    public IReadOnlyList<string> WarningHashes { get; init; } = [];

    // El detalle lleva los nombres dentro de la tesela: no tiene capa Labels.
    private static TileSource Street(string name, TileRecolor recolor) =>
        new(name, EsriStreet, [], EsriStreetMaxZoom, EsriStreetAttribution, Recolor: recolor)
        {
            WarningHashes = [EsriStreetWarningHash],
        };
}
