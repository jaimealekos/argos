using System.IO;
using System.Text.Json.Nodes;

namespace Argos.Core.Negatives;

/// <summary>Estado del enlace entre un carrete y una carpeta de la colección.</summary>
public enum RollLinkState
{
    /// <summary>El carrete tiene carpeta con fotos.</summary>
    Linked,

    /// <summary>El carrete no tiene carpeta.</summary>
    NoFolder,

    /// <summary>El carrete tiene carpeta, pero la carpeta está vacía.</summary>
    EmptyFolder,
}

/// <summary>Un carrete con su enlace. Los campos de texto vienen tal cual del JSON ("" si faltan).</summary>
public sealed record RollLink(
    string Id, string Code, string Camera, string Film, string Iso, string Status,
    string Format, string Exposures, string Loaded, string Finished, string Developed,
    string Lab, string Developer, string Archive, string Notes,
    RollLinkState State, string? FolderRelPath, int PhotoCount, bool AutoCreatedEmpty);

/// <summary>Carpeta de primer nivel sin carrete.</summary>
public sealed record UnlinkedFolder(string RelPath, int PhotoCount);

/// <summary>Problemas para la hoja «Revisión de enlaces» (propuesta 11).</summary>
public sealed record LinkIssue(string Kind, string Code, string? FolderRelPath, string Message);

/// <summary>Carretes, carpetas sin carrete y problemas de enlace de una colección de negativos.</summary>
public sealed record LinkSnapshot(
    IReadOnlyList<RollLink> Rolls, IReadOnlyList<UnlinkedFolder> UnlinkedFolders,
    IReadOnlyList<LinkIssue> Issues);

/// <summary>
/// Calcula el enlace entre los carretes de <c>almendros.json</c> y las carpetas de primer nivel
/// de la colección, y hace las operaciones de código y enlace que pide la página Negativos.
/// El enlace no se guarda: un carrete está enlazado si existe una carpeta con su mismo código
/// (ordinal sin distinguir mayúsculas, sin espacios a los lados).
/// </summary>
public static class NegativesLinker
{
    private const string ScannedWithoutFolder = "scanned-without-folder";
    private const string EmptyFolder = "empty-folder";
    private const string NearDuplicate = "near-duplicate";
    private const string AutoCreatedEmpty = "auto-created-empty";

    /// <summary>
    /// Lee <c>almendros.json</c> y las carpetas de primer nivel. <paramref name="photoCounts"/>
    /// trae el número de fotos por carpeta de primer nivel (rel path → nº, subcarpetas incluidas);
    /// lo da quien llama desde argos.db. Sin <c>almendros.json</c> devuelve una instantánea vacía.
    /// </summary>
    public static LinkSnapshot Read(string collectionRoot, IReadOnlyDictionary<string, int> photoCounts)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        ArgumentNullException.ThrowIfNull(photoCounts);

        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run(dataDirectory, () => ReadCore(root, photoCounts));
    }

    /// <summary>
    /// Cambia el código de un carrete (<paramref name="rollId"/>) a <paramref name="newCode"/> y pone
    /// <c>mod</c> a la hora actual. Antes guarda la copia diaria. Error si el id no existe o si otro
    /// carrete ya tiene ese código.
    /// </summary>
    public static void RenameCode(string collectionRoot, string rollId, string newCode)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (string.IsNullOrWhiteSpace(rollId))
            throw new ArgumentException("El identificador del carrete no puede estar vacío.", nameof(rollId));

        string code = (newCode ?? string.Empty).Trim();
        if (code.Length == 0)
            throw new AlmendrosDataException("El código nuevo no puede estar vacío.");

        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        AlmendrosFileLock.Run(dataDirectory, () =>
        {
            JsonObject document = LoadDocument(dataDirectory, rollId);
            JsonObject target = FindByIdOrThrow(document, rollId);
            JsonObject? occupant = FindByCode(document, code);
            if (occupant is not null && !ReferenceEquals(occupant, target))
                throw DuplicateCode(code);

            target["codigo"] = code;
            target["mod"] = AlmendrosDocument.NowIso();
            AlmendrosDocument.WriteWithBackup(dataDirectory, document);
        });
    }

    /// <summary>
    /// Enlace manual (propuesta 5): el carrete <paramref name="rollId"/> pasa a llamarse como la
    /// carpeta <paramref name="folderName"/>. Si había un carrete con ese código creado
    /// automáticamente y vacío, se borra (marca en la papelera). Si tenía datos, error. Devuelve el
    /// id del carrete borrado, o null.
    /// </summary>
    public static string? LinkToFolder(string collectionRoot, string rollId, string folderName)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (string.IsNullOrWhiteSpace(rollId))
            throw new ArgumentException("El identificador del carrete no puede estar vacío.", nameof(rollId));
        if (string.IsNullOrWhiteSpace(folderName))
            throw new AlmendrosDataException("El nombre de la carpeta no puede estar vacío.");

        string name = folderName.Trim();
        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run<string?>(dataDirectory, () =>
        {
            JsonObject document = LoadDocument(dataDirectory, rollId);
            JsonObject target = FindByIdOrThrow(document, rollId);
            if (string.Equals(Text(target, "codigo").Trim(), name, StringComparison.OrdinalIgnoreCase))
                return null;

            string now = AlmendrosDocument.NowIso();
            string? removedId = RemoveOccupantIfEmpty(document, FindByCode(document, name), now);
            target["codigo"] = name;
            target["mod"] = now;
            AlmendrosDocument.WriteWithBackup(dataDirectory, document);
            return removedId;
        });
    }

    /// <summary>
    /// Carpeta renombrada (propuesta 6): el carrete cuyo código es <paramref name="oldName"/> pasa a
    /// <paramref name="newName"/>. Si ya existe un carrete <paramref name="newName"/> creado
    /// automáticamente y vacío, se borra como en <see cref="LinkToFolder"/>. Devuelve true si había
    /// carrete <paramref name="oldName"/>.
    /// </summary>
    public static bool FollowFolderRename(string collectionRoot, string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(collectionRoot))
            throw new ArgumentException("La ruta de la colección no puede estar vacía.", nameof(collectionRoot));
        if (string.IsNullOrWhiteSpace(newName))
            throw new AlmendrosDataException("El nombre nuevo de la carpeta no puede estar vacío.");

        string oldCode = (oldName ?? string.Empty).Trim();
        string newCode = newName.Trim();
        string root = Path.GetFullPath(collectionRoot);
        string dataDirectory = Path.Combine(root, "_argos", "almendros");
        return AlmendrosFileLock.Run(dataDirectory, () =>
        {
            string file = AlmendrosDocument.DataFilePath(root);
            if (!File.Exists(file))
                return false;

            JsonObject document = AlmendrosDocument.LoadFile(file);
            JsonObject? target = oldCode.Length == 0 ? null : FindByCode(document, oldCode);
            if (target is null)
                return false;

            if (string.Equals(Text(target, "codigo").Trim(), newCode, StringComparison.Ordinal))
                return true;

            string now = AlmendrosDocument.NowIso();
            // Un renombrado solo de mayúsculas encuentra al propio carrete: no es un ocupante.
            JsonObject? occupant = FindByCode(document, newCode);
            RemoveOccupantIfEmpty(document, ReferenceEquals(occupant, target) ? null : occupant, now);
            target["codigo"] = newCode;
            target["mod"] = now;
            AlmendrosDocument.WriteWithBackup(dataDirectory, document);
            return true;
        });
    }

    private static LinkSnapshot ReadCore(string root, IReadOnlyDictionary<string, int> photoCounts)
    {
        string file = AlmendrosDocument.DataFilePath(root);
        if (!File.Exists(file))
            return new LinkSnapshot([], [], []);

        JsonObject document = AlmendrosDocument.LoadFile(file);
        IReadOnlyList<string> folders = AlmendrosDocument.TopLevelFolders(root);

        var folderByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders)
            folderByName.TryAdd(folder.Trim(), folder);

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> pair in photoCounts)
        {
            if (!string.IsNullOrWhiteSpace(pair.Key))
                counts[pair.Key.Trim()] = pair.Value;
        }

        var rolls = new List<RollLink>();
        var linkedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? node in AlmendrosDocument.Carretes(document))
        {
            if (node is not JsonObject carrete)
                continue;

            string code = Text(carrete, "codigo");
            string? folder = code.Trim().Length > 0 && folderByName.TryGetValue(code.Trim(), out string? match)
                ? match
                : null;
            int photoCount = folder is not null && counts.TryGetValue(folder.Trim(), out int count) ? count : 0;
            RollLinkState state = folder is null
                ? RollLinkState.NoFolder
                : photoCount == 0 ? RollLinkState.EmptyFolder : RollLinkState.Linked;

            if (folder is not null)
                linkedFolders.Add(folder);

            rolls.Add(new RollLink(
                Text(carrete, "id"),
                code,
                Text(carrete, "camara"),
                Text(carrete, "pelicula"),
                Text(carrete, "iso"),
                Text(carrete, "estado"),
                Text(carrete, "formato"),
                Text(carrete, "exposiciones"),
                Text(carrete, "carga"),
                Text(carrete, "fin"),
                Text(carrete, "revelado"),
                Text(carrete, "laboratorio"),
                Text(carrete, "revelador"),
                Text(carrete, "archivo"),
                Text(carrete, "notas"),
                state,
                folder,
                photoCount,
                IsAutoCreatedEmpty(carrete)));
        }

        var unlinkedFolders = new List<UnlinkedFolder>();
        foreach (string folder in folders)
        {
            if (!linkedFolders.Contains(folder))
                unlinkedFolders.Add(new UnlinkedFolder(folder, counts.GetValueOrDefault(folder.Trim())));
        }

        var issues = new List<LinkIssue>();
        foreach (RollLink roll in rolls)
        {
            if (roll.State == RollLinkState.NoFolder && ExpectsFolder(roll.Status))
            {
                issues.Add(new LinkIssue(
                    ScannedWithoutFolder, roll.Code, null,
                    $"El carrete {roll.Code} está {roll.Status} pero no tiene carpeta; " +
                    $"crea la carpeta {roll.Code} o corrige su código."));
            }

            if (roll.State == RollLinkState.EmptyFolder)
            {
                issues.Add(new LinkIssue(
                    EmptyFolder, roll.Code, roll.FolderRelPath,
                    $"La carpeta {roll.FolderRelPath} del carrete {roll.Code} está vacía; " +
                    "añade las fotos o corrige el enlace."));
            }

            // Un carrete creado por la sincronización y todavía vacío que se ha quedado sin carpeta
            // es un resto: conviene revisarlo para enlazarlo o fusionarlo.
            if (roll.AutoCreatedEmpty && roll.State == RollLinkState.NoFolder)
            {
                issues.Add(new LinkIssue(
                    AutoCreatedEmpty, roll.Code, null,
                    $"El carrete {roll.Code} se creó automáticamente y está vacío; " +
                    "enlázalo con su carpeta o fusiónalo a mano."));
            }
        }

        foreach (RollLink roll in rolls)
        {
            if (roll.State != RollLinkState.NoFolder)
                continue;

            foreach (UnlinkedFolder folder in unlinkedFolders)
            {
                if (!IsNearDuplicate(roll.Code, folder.RelPath))
                    continue;

                issues.Add(new LinkIssue(
                    NearDuplicate, roll.Code, folder.RelPath,
                    $"El carrete {roll.Code} y la carpeta {folder.RelPath} parecen el mismo; " +
                    "enlázalos para no duplicar el carrete."));
            }
        }

        return new LinkSnapshot(rolls, unlinkedFolders, issues);
    }

    /// <summary>Estados en los que se espera que el carrete ya tenga carpeta.</summary>
    private static bool ExpectsFolder(string status) =>
        string.Equals(status.Trim(), "Escaneado", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status.Trim(), "Archivado", StringComparison.OrdinalIgnoreCase);

    private static bool IsNearDuplicate(string code, string folder)
    {
        if (string.Equals(code.Trim(), folder.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        return AlmendrosImport.MatchByNumber(code.Trim(), [folder.Trim()]) is not null;
    }

    /// <summary>Creado automáticamente y vacío: todos los campos del carrete vacíos salvo código y cámara.</summary>
    private static bool IsAutoCreatedEmpty(JsonObject carrete)
    {
        foreach (string field in AlmendrosDocument.CarreteFields)
        {
            if (field is "codigo" or "camara")
                continue;

            if (!IsEmptyValue(carrete[field]))
                return false;
        }

        return true;
    }

    private static bool IsEmptyValue(JsonNode? node) => node switch
    {
        null => true,
        JsonValue value when value.TryGetValue(out string? text) => string.IsNullOrWhiteSpace(text),
        JsonArray array => array.Count == 0,
        JsonObject obj => obj.Count == 0,
        _ => false,
    };

    private static string Text(JsonObject carrete, string field) =>
        carrete[field] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

    private static JsonObject LoadDocument(string dataDirectory, string rollId)
    {
        string file = Path.Combine(dataDirectory, AlmendrosStore.DataFileName);
        if (!File.Exists(file))
            throw MissingRoll(rollId);

        return AlmendrosDocument.LoadFile(file);
    }

    private static JsonObject FindByIdOrThrow(JsonObject document, string rollId)
    {
        foreach (JsonNode? node in AlmendrosDocument.Carretes(document))
        {
            if (node is JsonObject carrete && string.Equals(Text(carrete, "id"), rollId, StringComparison.Ordinal))
                return carrete;
        }

        throw MissingRoll(rollId);
    }

    private static JsonObject? FindByCode(JsonObject document, string code)
    {
        string trimmed = code.Trim();
        foreach (JsonNode? node in AlmendrosDocument.Carretes(document))
        {
            if (node is JsonObject carrete &&
                string.Equals(Text(carrete, "codigo").Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return carrete;
            }
        }

        return null;
    }

    /// <summary>
    /// Si el carrete que ocupa el código es automático y vacío, lo quita del array y lo marca en la
    /// papelera. Si tiene datos, lanza el error de fusión manual. Devuelve el id borrado, o null.
    /// </summary>
    private static string? RemoveOccupantIfEmpty(JsonObject document, JsonObject? occupant, string stamp)
    {
        if (occupant is null)
            return null;

        if (!IsAutoCreatedEmpty(occupant))
        {
            throw new AlmendrosDataException(
                $"El carrete {Text(occupant, "codigo").Trim()} tiene datos; no se borra al enlazar. " +
                "Fusiónalos a mano");
        }

        string id = Text(occupant, "id");
        AlmendrosDocument.Carretes(document).Remove(occupant);

        ((JsonArray)document["papelera"]!).Add(new JsonObject { ["k"] = id, ["mod"] = stamp });
        return id;
    }

    private static AlmendrosDataException MissingRoll(string rollId) =>
        new($"No existe el carrete {rollId} en almendros.json; recarga la pestaña Negativos");

    private static AlmendrosDataException DuplicateCode(string code) =>
        new($"Ya hay un carrete con el código {code}; cámbialo antes en su ficha");
}
