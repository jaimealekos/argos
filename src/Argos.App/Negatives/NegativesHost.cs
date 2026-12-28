using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Negatives;

namespace Argos.App.Negatives;

/// <summary>Datos que la página necesita para pintar el enlace entre carretes y carpetas.</summary>
public sealed record NegativesData(
    string Collection,
    LinkSnapshot Snapshot,
    int TotalPhotos,
    IReadOnlyDictionary<string, IReadOnlyList<long>> PhotosByFolder);

/// <summary>Foto candidata para servir su miniatura por la dirección interna del navegador.</summary>
public sealed record NegativesThumbnail(long MtimeUtc, string AbsolutePath, bool Missing);

/// <summary>Foto de la carpeta de un carrete con la fecha que tiene ahora (para la previa de fechas).</summary>
public sealed record RollPhotoEntry(long Id, string Name, string? Taken);

/// <summary>
/// Órdenes <c>argos_*</c> y eventos de la página Negativos. Reúne aquí la traducción del enlace a
/// JSON y las acciones del anfitrión, con dobles inyectables, para que la vista no crezca.
/// </summary>
public sealed class NegativesHost
{
    private const string ThumbnailPrefix = "/argos/miniatura/";

    /// <summary>Crea el anfitrión de una colección.</summary>
    public NegativesHost(string collectionRoot, string host)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("El host de la página no puede estar vacío.", nameof(host));

        CollectionRoot = Path.GetFullPath(collectionRoot);
        Host = host;
    }

    /// <summary>Ruta completa de la colección.</summary>
    public string CollectionRoot { get; }

    /// <summary>Host interno del WebView2 de esta colección.</summary>
    public string Host { get; }

    /// <summary>Lee los carretes, las carpetas y los recuentos de la colección.</summary>
    public Func<NegativesData>? LoadData { get; set; }

    /// <summary>Colección abierta en solo lectura: no se pueden cambiar los carretes.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Envía un evento JSON a la página; null mientras no haya WebView2.</summary>
    public Action<JsonObject>? PostEvent { get; set; }

    /// <summary>La página ya puede recibir eventos.</summary>
    public bool Ready { get; set; }

    private string? _pendingRoll;
    private readonly Dictionary<string, PendingDates> _pendingDates = new(StringComparer.Ordinal);

    /// <summary>Fotos de primer nivel y sus subcarpetas, para las fechas y la hoja de contactos.</summary>
    public Func<string, IReadOnlyList<RollPhotoEntry>>? ReadRollPhotos { get; set; }

    /// <summary>Escribe la fecha ISO en las fotos indicadas (Catalog.SetTaken, deshacible).</summary>
    public Action<IReadOnlyList<long>, string>? ApplyTaken { get; set; }

    /// <summary>Escribe cámara, película y forzado en el XMP; devuelve los errores por foto.</summary>
    public Func<RollLink, Task<IReadOnlyList<string>>>? SaveFilmToPhotos { get; set; }

    /// <summary>Abre la hoja de contactos del carrete.</summary>
    public Func<RollLink, Task>? PrintContactSheet { get; set; }

    /// <summary>Va a Carpetas y empieza una entrevista sobre el carrete.</summary>
    public Func<RollLink, Task>? StartInterview { get; set; }

    /// <summary>Relee los carretes después de escribir en almendros.json.</summary>
    public Func<Task>? Refresh { get; set; }

    /// <summary>Cambia a Carpetas con la carpeta indicada y su primera foto.</summary>
    public Action<string, long?>? OpenFolder { get; set; }

    /// <summary>Pone el foco en la caja de búsqueda de Argos.</summary>
    public Action? FocusSearch { get; set; }

    /// <summary>Foto cuyo JPEG se sirve para una miniatura, o null si no existe.</summary>
    public Func<long, NegativesThumbnail?>? FindThumbnail { get; set; }

    /// <summary>Miniatura ya guardada en `thumbs.db`, o null.</summary>
    public Func<long, long, byte[]?>? ReadThumbnail { get; set; }

    /// <summary>Guarda la miniatura recién generada.</summary>
    public Action<long, long, byte[]>? StoreThumbnail { get; set; }

    /// <summary>Ejecuta una orden de la página y devuelve su resultado JSON.</summary>
    public async Task<JsonNode?> InvokeAsync(string command, JsonObject? arguments)
    {
        switch (command)
        {
            case "argos_enlaces":
            {
                NegativesData data = await Task.Run(Data);
                return EnlacesJson(
                    data.Snapshot, data.Collection, Host, data.TotalPhotos, data.PhotosByFolder);
            }
            case "argos_abre_carpeta":
            {
                string folder = RequiredText(arguments, "carpeta");
                NegativesData data = await Task.Run(Data);
                OpenFolder?.Invoke(folder, FirstPhoto(data, folder));
                return null;
            }
            case "argos_enlaza":
            {
                EnsureWritable();
                string id = RequiredText(arguments, "id");
                string folder = RequiredText(arguments, "carpeta");
                string? removed = await Task.Run(() => NegativesLinker.LinkToFolder(CollectionRoot, id, folder));
                await RefreshAfterWriteAsync();
                return new JsonObject { ["borrado"] = removed };
            }
            case "argos_renombra":
            {
                EnsureWritable();
                string id = RequiredText(arguments, "id");
                string code = RequiredText(arguments, "codigo");
                await Task.Run(() => NegativesLinker.RenameCode(CollectionRoot, id, code));
                await RefreshAfterWriteAsync();
                return null;
            }
            case "argos_fechas_previa":
                return PreviewDates(RequiredText(arguments, "id"));
            case "argos_fechas_aplica":
                return ApplyDates(RequiredText(arguments, "id"));
            case "argos_xmp_carrete":
            {
                EnsureWritable();
                RollLink roll = FindLinkedRoll(RequiredText(arguments, "id"));
                if (SaveFilmToPhotos is null)
                    throw new AlmendrosStoreException("Esta ventana no puede escribir en las fotos.");

                IReadOnlyList<string> errors = await SaveFilmToPhotos(roll);
                IReadOnlyList<RollPhotoEntry> photos =
                    ReadRollPhotos?.Invoke(roll.FolderRelPath!) ?? [];
                return new JsonObject
                {
                    ["fotos"] = photos.Count,
                    ["errores"] = ToJsonArray(errors),
                };
            }
            case "argos_contactos":
            {
                RollLink roll = FindLinkedRoll(RequiredText(arguments, "id"));
                if (PrintContactSheet is null)
                    throw new AlmendrosStoreException("Esta ventana no puede imprimir la hoja de contactos.");
                await PrintContactSheet(roll);
                return null;
            }
            case "argos_entrevista":
            {
                RollLink roll = FindLinkedRoll(RequiredText(arguments, "id"));
                if (StartInterview is null)
                    throw new AlmendrosStoreException("Esta ventana no puede grabar entrevistas.");
                await StartInterview(roll);
                return null;
            }
            case "argos_foco_busqueda":
                FocusSearch?.Invoke();
                return null;
            default:
                throw new AlmendrosStoreException(
                    $"La orden «{command}» no existe en la página de Negativos.");
        }
    }

    /// <summary>
    /// Traduce el enlace de los carretes a los nombres de campo que espera la página. Las
    /// miniaturas son las primeras cuatro fotos de cada carpeta, que llegan en
    /// <paramref name="photosByFolder"/> ya en orden natural.
    /// </summary>
    public static JsonObject EnlacesJson(
        LinkSnapshot snapshot, string collection, string host, int totalPhotos,
        IReadOnlyDictionary<string, IReadOnlyList<long>> photosByFolder)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(photosByFolder);

        var photos = new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IReadOnlyList<long>> pair in photosByFolder)
            photos[pair.Key.Trim()] = pair.Value;

        IReadOnlyList<long> PhotosOf(string? folder) =>
            folder is not null && photos.TryGetValue(folder.Trim(), out IReadOnlyList<long>? ids)
                ? ids
                : Array.Empty<long>();

        string? FirstUrl(string? folder)
        {
            IReadOnlyList<long> ids = PhotosOf(folder);
            return ids.Count > 0 ? ThumbnailUrl(host, ids[0]) : null;
        }

        JsonArray Miniatures(string? folder)
        {
            var array = new JsonArray();
            foreach (long id in PhotosOf(folder).Take(4))
                array.Add(ThumbnailUrl(host, id));
            return array;
        }

        var rolls = new JsonArray();
        foreach (RollLink roll in snapshot.Rolls)
        {
            rolls.Add(new JsonObject
            {
                ["id"] = roll.Id,
                ["enlace"] = LinkName(roll.State),
                ["carpeta"] = roll.FolderRelPath,
                ["fotos"] = roll.PhotoCount,
                ["autoVacio"] = roll.AutoCreatedEmpty,
                ["miniaturas"] = Miniatures(roll.FolderRelPath),
            });
        }

        var folders = new JsonArray();
        foreach (UnlinkedFolder folder in snapshot.UnlinkedFolders)
        {
            folders.Add(new JsonObject
            {
                ["carpeta"] = folder.RelPath,
                ["fotos"] = folder.PhotoCount,
                ["miniatura"] = FirstUrl(folder.RelPath),
            });
        }

        var issues = new JsonArray();
        foreach (LinkIssue issue in snapshot.Issues)
        {
            issues.Add(new JsonObject
            {
                ["tipo"] = issue.Kind,
                ["codigo"] = issue.Code,
                ["carpeta"] = issue.FolderRelPath,
                ["mensaje"] = issue.Message,
            });
        }

        return new JsonObject
        {
            ["coleccion"] = collection,
            ["totalFotos"] = totalPhotos,
            ["carretes"] = rolls,
            ["carpetasSinCarrete"] = folders,
            ["revision"] = issues,
        };
    }

    /// <summary>Evento que avisa a la página de que los datos de Almendros han cambiado.</summary>
    public static JsonObject EventoDatosCambiados() =>
        new() { ["evento"] = "datos-cambiados" };

    /// <summary>Evento que avisa a la página de que los enlaces han cambiado.</summary>
    public static JsonObject EventoEnlacesCambiados() =>
        new() { ["evento"] = "enlaces-cambiados" };

    /// <summary>Evento de un carrete nuevo, enlazado o renombrado.</summary>
    public static JsonObject EventoEnlace(string tipo, string id, string codigo, string? anterior = null)
    {
        var json = new JsonObject
        {
            ["evento"] = "enlace",
            ["tipo"] = tipo,
            ["id"] = id,
            ["codigo"] = codigo,
        };
        if (anterior is not null)
            json["anterior"] = anterior;
        return json;
    }

    /// <summary>Evento de cambio de tema con las variables CSS de Argos.</summary>
    public static JsonObject EventoTema(string tema, IReadOnlyDictionary<string, string> vars)
    {
        ArgumentNullException.ThrowIfNull(vars);
        var variables = new JsonObject();
        foreach (KeyValuePair<string, string> pair in vars)
            variables[pair.Key] = pair.Value;
        return new JsonObject { ["evento"] = "tema", ["tema"] = tema, ["vars"] = variables };
    }

    /// <summary>Evento con el texto que se está escribiendo en la caja de búsqueda de Argos.</summary>
    public static JsonObject EventoBusca(string texto) =>
        new() { ["evento"] = "busca", ["texto"] = texto };

    /// <summary>Evento para abrir la ficha de un carrete.</summary>
    public static JsonObject EventoAbreFicha(string id) =>
        new() { ["evento"] = "abre-ficha", ["id"] = id };

    /// <summary>Color de WPF en notación CSS: la opacidad va al final y solo si no es opaco.</summary>
    public static string CssColor(System.Windows.Media.Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}" + (color.A == byte.MaxValue ? "" : $"{color.A:X2}");

    /// <summary>
    /// Variables CSS de la página a partir de los recursos de tema de Argos. <paramref name="color"/>
    /// devuelve el color de un recurso (<c>#rrggbb</c>) y <paramref name="bodyFont"/> la familia del
    /// texto. Los recursos que no existan caen en el valor de Almendros del tema.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ThemeVariables(
        bool dark, Func<string, string?> color)
    {
        ArgumentNullException.ThrowIfNull(color);

        string Pick(string key, string fallback) => color(key) ?? fallback;
        string Default(string darkValue, string lightValue) => dark ? darkValue : lightValue;

        return new Dictionary<string, string>
        {
            ["--negro"] = Pick("Argos.Brush.Window", Default("#0A0C12", "#F2F0E9")),
            // No hay Argos.Brush.FillSubtle: el segundo fondo es Surface.
            ["--carbon"] = Pick("Argos.Brush.Surface", Default("#0A0C12", "#F2F0E9")),
            ["--panel"] = Pick("Argos.Brush.Card", Default("#12151D", "#FBFAF6")),
            ["--linea"] = Pick("Argos.Brush.StrokeSubtle", Default("#FFFFFF12", "#D9D5C8")),
            // No hay Argos.Brush.Stroke: el trazo fuerte es StrokeControl.
            ["--linea2"] = Pick("Argos.Brush.StrokeControl", Default("#FFFFFF29", "#12151D38")),
            ["--texto"] = Pick("Argos.Brush.TextPrimary", Default("#F2F0E9", "#12151D")),
            ["--texto2"] = Pick("Argos.Brush.TextSecondary", Default("#B9B7AD", "#4F4D46")),
            ["--texto3"] = Pick("Argos.Brush.TextTertiary", Default("#8A887F", "#66645C")),
            ["--naranja"] = Pick("Argos.Brush.Accent", Default("#E8C268", "#A8730A")),
            ["--naranja2"] = Pick("Argos.Brush.Accent", Default("#E8C268", "#A8730A")),
            // El acento de relleno no contrasta lo bastante como texto en modo día.
            ["--naranja-texto"] = Pick("Argos.Brush.AccentText", Default("#E8C268", "#7A5A10")),
            ["--aviso"] = Pick("Argos.Brush.Warning", Default("#F0B48A", "#8A3F08")),
            ["--sobre-naranja"] = Pick("Argos.Brush.OnAccent", "#0A0C12"),
        };
    }

    /// <summary>
    /// Comprueba si la dirección es una miniatura de este host y devuelve su id. Una URL de otro
    /// host, un id no numérico o un id no positivo no valen.
    /// </summary>
    public static bool TryParseThumbnailUri(string uri, string host, out long photoId)
    {
        photoId = 0;
        if (string.IsNullOrWhiteSpace(uri) || string.IsNullOrWhiteSpace(host))
            return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
            return false;
        if (parsed.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(parsed.Host, ThumbnailHost(host), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string path = parsed.AbsolutePath;
        if (!path.StartsWith(ThumbnailPrefix, StringComparison.Ordinal))
            return false;

        string text = path[ThumbnailPrefix.Length..];
        return text.Length > 0 &&
               text.All(static c => c is >= '0' and <= '9') &&
               long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out photoId) &&
               photoId > 0;
    }

    /// <summary>
    /// JPEG de la miniatura pedida, o null si la dirección no es una miniatura, el id no existe o
    /// el fichero no se puede leer. No lanza: la vista responde 404 con null.
    /// </summary>
    public byte[]? Thumbnail(string uri)
    {
        if (!TryParseThumbnailUri(uri, Host, out long photoId))
            return null;

        try
        {
            NegativesThumbnail? photo = FindThumbnail?.Invoke(photoId);
            if (photo is null || photo.Missing)
                return null;

            byte[]? cached = ReadThumbnail?.Invoke(photoId, photo.MtimeUtc);
            if (cached is not null)
                return cached;

            if (!File.Exists(photo.AbsolutePath))
                return null;

            byte[] jpeg = ThumbnailService.Create(photo.AbsolutePath, out _);
            StoreThumbnail?.Invoke(photoId, photo.MtimeUtc, jpeg);
            return jpeg;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo servir la miniatura de la foto {photoId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Manda el texto de búsqueda de la barra de Argos a la página.</summary>
    public void SendSearch(string texto) => PostEvent?.Invoke(EventoBusca(texto ?? string.Empty));

    /// <summary>Abre la ficha de un carrete; si la página aún no está lista, queda pendiente.</summary>
    public void OpenRoll(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;
        if (!Ready || PostEvent is null)
        {
            _pendingRoll = id;
            return;
        }

        PostEvent(EventoAbreFicha(id));
    }

    /// <summary>Deja la ficha para cuando la página termine de cargar o recargar.</summary>
    public void QueueRoll(string id)
    {
        if (!string.IsNullOrWhiteSpace(id))
            _pendingRoll = id;
    }

    /// <summary>Manda la ficha que quedó pendiente cuando la página termina de cargar.</summary>
    public void FlushPending()
    {
        if (!Ready || PostEvent is null || _pendingRoll is null)
            return;
        PostEvent(EventoAbreFicha(_pendingRoll));
        _pendingRoll = null;
    }

    private JsonObject PreviewDates(string id)
    {
        RollLink roll = FindLinkedRoll(id);
        if (ReadRollPhotos is null)
            throw new AlmendrosStoreException("Esta ventana no puede leer las fotos del carrete.");

        RollDate? date = RollDates.TryParse(roll.Loaded, roll.Finished);
        if (date is null)
        {
            return new JsonObject
            {
                ["aplicable"] = false,
                ["motivo"] = "La fecha del carrete no se entiende. Escribe «cargado el» o «terminado el» " +
                             "como 25/05/78, 05/1978 o 1978 y vuelve a intentarlo.",
            };
        }

        IReadOnlyList<RollPhotoEntry> photos = ReadRollPhotos(roll.FolderRelPath!);
        var entries = new RollPhotoDate[photos.Count];
        for (int index = 0; index < photos.Count; index++)
            entries[index] = new RollPhotoDate(photos[index].Id, photos[index].Taken);

        RollDateSelection selection = RollDates.Select(date.Value, entries);
        var selected = new HashSet<long>(selection.PhotoIds);
        var affected = new JsonArray();
        foreach (RollPhotoEntry photo in photos)
        {
            if (!selected.Contains(photo.Id))
                continue;

            affected.Add(new JsonObject
            {
                ["id"] = photo.Id,
                ["nombre"] = photo.Name,
                ["actual"] = photo.Taken,
            });
        }

        _pendingDates[roll.Id] = new PendingDates(date.Value);
        return new JsonObject
        {
            ["aplicable"] = true,
            ["fecha"] = FormatDate(date.Value),
            ["fuente"] = RollDates.TryParse(roll.Loaded) is not null ? "cargado" : "terminado",
            ["total"] = photos.Count,
            ["completas"] = selection.FullDateCount,
            ["fotos"] = affected,
        };
    }

    private JsonObject ApplyDates(string id)
    {
        EnsureWritable();
        if (!_pendingDates.Remove(id, out PendingDates? pending))
        {
            throw new AlmendrosStoreException(
                "No hay una previa de fechas para este carrete; vuelve a pulsar «Aplicar fechas a las fotos».");
        }

        RollLink roll = FindLinkedRoll(id);
        if (ReadRollPhotos is null)
            throw new AlmendrosStoreException("Esta ventana no puede leer las fotos del carrete.");

        // La previa pudo quedar antigua: se vuelve a calcular con las fechas de ahora para no
        // pisar una fecha completa que se haya puesto entre la previa y el «Aplicar».
        IReadOnlyList<RollPhotoEntry> photos = ReadRollPhotos(roll.FolderRelPath!);
        var entries = new RollPhotoDate[photos.Count];
        for (int index = 0; index < photos.Count; index++)
            entries[index] = new RollPhotoDate(photos[index].Id, photos[index].Taken);

        RollDateSelection selection = RollDates.Select(pending.Date, entries);
        if (selection.PhotoIds.Count > 0)
        {
            if (ApplyTaken is null)
                throw new AlmendrosStoreException("Esta ventana no puede cambiar la fecha de las fotos.");
            ApplyTaken(selection.PhotoIds, pending.Date.ToTaken());
        }

        return new JsonObject
        {
            ["fotos"] = selection.PhotoIds.Count,
            ["completas"] = selection.FullDateCount,
            ["fecha"] = FormatDate(pending.Date),
        };
    }

    /// <summary>Carrete con carpeta y fotos: las acciones de 30–35 solo valen enlazados.</summary>
    private RollLink FindLinkedRoll(string id)
    {
        RollLink roll = FindRoll(id);
        if (roll.State != RollLinkState.Linked || roll.FolderRelPath is null)
        {
            throw new AlmendrosStoreException(
                $"El carrete {roll.Code} no tiene carpeta con fotos; enlázalo antes de continuar.");
        }

        return roll;
    }

    private RollLink FindRoll(string id)
    {
        NegativesData data = Data();
        foreach (RollLink roll in data.Snapshot.Rolls)
        {
            if (string.Equals(roll.Id, id, StringComparison.Ordinal))
                return roll;
        }

        throw new AlmendrosStoreException(
            $"No existe el carrete {id} en almendros.json; recarga la pestaña Negativos.");
    }

    private async Task RefreshAfterWriteAsync()
    {
        if (Refresh is not null)
            await Refresh();
    }

    private static string FormatDate(RollDate date) => date.Precision switch
    {
        DatePrecision.Day => $"{date.Year:0000}-{date.Month:00}-{date.Day:00}",
        DatePrecision.Month => $"{date.Year:0000}-{date.Month:00}",
        _ => $"{date.Year:0000}",
    };

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
            array.Add(value);
        return array;
    }

    private sealed record PendingDates(RollDate Date);

    private void EnsureWritable()
    {
        if (ReadOnly)
            throw new AlmendrosStoreException(
                "Esta colección está abierta en solo lectura; no se pueden cambiar los carretes");
    }

    private NegativesData Data() =>
        LoadData?.Invoke() ?? throw new AlmendrosStoreException(
            "La pestaña Negativos no puede leer los carretes de la colección.");

    private static long? FirstPhoto(NegativesData data, string folder)
    {
        foreach (KeyValuePair<string, IReadOnlyList<long>> pair in data.PhotosByFolder)
        {
            if (string.Equals(pair.Key.Trim(), folder.Trim(), StringComparison.OrdinalIgnoreCase))
                return pair.Value.Count > 0 ? pair.Value[0] : null;
        }

        return null;
    }

    private static string RequiredText(JsonObject? arguments, string name)
    {
        if (arguments?[name] is not JsonValue value || !value.TryGetValue(out string? text) ||
            string.IsNullOrWhiteSpace(text))
        {
            throw new AlmendrosStoreException($"Falta el argumento «{name}».");
        }

        return text;
    }

    private static string LinkName(RollLinkState state) => state switch
    {
        RollLinkState.Linked => "enlazado",
        RollLinkState.EmptyFolder => "carpeta-vacia",
        _ => "sin-carpeta",
    };

    /// <summary>
    /// Host de las miniaturas: distinto del de la página, que WebView2 sirve desde su carpeta y no
    /// pasaría por WebResourceRequested. Así cada miniatura llega siempre al manejador de Argos.
    /// </summary>
    public static string ThumbnailHost(string host) => "mini-" + host;

    private static string ThumbnailUrl(string host, long photoId) =>
        $"https://{ThumbnailHost(host)}{ThumbnailPrefix}{photoId.ToString(CultureInfo.InvariantCulture)}";
}
