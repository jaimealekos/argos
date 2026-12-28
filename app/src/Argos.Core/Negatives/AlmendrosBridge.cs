using System.Text.Json.Nodes;

namespace Argos.Core.Negatives;

/// <summary>
/// Órdenes que la página de Almendros invoca a través de <c>window.__TAURI__.core.invoke</c>.
/// Las de fichero trabajan dentro de la carpeta de datos de la colección; las de diálogo y enlace
/// se delegan al anfitrión de la aplicación.
/// </summary>
public sealed class AlmendrosBridge
{
    private readonly AlmendrosStore _store;

    /// <summary>Crea el puente sobre una carpeta de datos.</summary>
    public AlmendrosBridge(AlmendrosStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Carpeta de datos del puente.</summary>
    public AlmendrosStore Store => _store;

    /// <summary>Diálogo «Guardar como»; devuelve false si el usuario cancela.</summary>
    public Func<string, string, Task<bool>>? ExportText { get; set; }

    /// <summary>Abre una URL en el navegador predeterminado.</summary>
    public Func<string, Task>? OpenLink { get; set; }

    /// <summary>
    /// Órdenes propias de la página de Argos (las que empiezan por <c>argos_</c>). Sin host,
    /// se comportan como una orden desconocida.
    /// </summary>
    public Func<string, JsonObject?, Task<JsonNode?>>? HostCommand { get; set; }

    /// <summary>Ejecuta una orden y devuelve el resultado JSON que espera la página.</summary>
    public async Task<JsonNode?> InvokeAsync(string command, JsonObject? arguments)
    {
        if (command.StartsWith("argos_", StringComparison.Ordinal))
        {
            if (HostCommand is null)
                throw UnknownOrder(command);
            return await HostCommand(command, arguments);
        }

        switch (command)
        {
            case "nombre_carpeta":
                return JsonValue.Create(_store.Name);
            case "existe":
                return JsonValue.Create(_store.Exists(Text(arguments, "relativa")));
            case "lee_texto":
                return JsonValue.Create(_store.ReadText(Text(arguments, "relativa")));
            case "escribe_texto":
                _store.WriteText(Text(arguments, "relativa"), Text(arguments, "texto"));
                return null;
            case "lista_carpeta":
                return ToJsonArray(_store.List(Text(arguments, "relativa")));
            case "borra_archivo":
                _store.DeleteFile(Text(arguments, "relativa"));
                return null;
            case "exporta_texto":
            {
                if (ExportText is null)
                    throw new AlmendrosStoreException("El diálogo de guardar no está disponible en esta ventana.");

                string name = Text(arguments, "nombre");
                string text = Text(arguments, "texto");
                return JsonValue.Create(await ExportText(name, text));
            }
            case "abre_enlace":
            {
                string url = Text(arguments, "url");
                EnsureAllowedLink(url);
                if (OpenLink is null)
                    throw new AlmendrosStoreException("No hay navegador disponible para abrir el enlace.");
                await OpenLink(url);
                return null;
            }
            default:
                throw UnknownOrder(command);
        }
    }

    private static AlmendrosStoreException UnknownOrder(string command) =>
        new($"La orden «{command}» no existe. La página de Almendros no puede hacer nada más que sus seis órdenes de fichero, exportar y abrir enlaces.");

    /// <summary>Comprueba que el enlace es http o https; si no, error con el texto de Almendros.</summary>
    public static void EnsureAllowedLink(string url)
    {
        if (!IsAllowedLink(url))
            throw new AlmendrosStoreException("Solo se abren enlaces http o https.");
    }

    /// <summary>Indica si la URL es http o https y absoluta.</summary>
    public static bool IsAllowedLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string Text(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not JsonValue value || !value.TryGetValue(out string? text))
            throw new AlmendrosStoreException($"Falta el argumento «{name}».");
        return text;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
            array.Add(value);
        return array;
    }
}
