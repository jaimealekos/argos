using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Argos.App.Shell;
using Argos.Core.Negatives;
using Argos.Core.Scanning;
using Argos.Core.Storage;

namespace Argos.App.Negatives;

/// <summary>
/// Lectura de los datos de enlace y seguimiento de los cambios de carpetas de la pestaña
/// Negativos. Vive fuera de la vista para que las consultas y las escrituras no ocupen el hilo
/// de interfaz.
/// </summary>
public sealed class NegativesFolderSync
{
    private static readonly IReadOnlyDictionary<string, int> NoPhotoCounts =
        new Dictionary<string, int>();

    private readonly AppServices _services;
    private readonly string _collectionRoot;
    private HashSet<string>? _knownTopFolders;

    /// <summary>Crea el sincronizador de una colección abierta.</summary>
    public NegativesFolderSync(AppServices services, string collectionRoot)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _collectionRoot = collectionRoot ?? throw new ArgumentNullException(nameof(collectionRoot));
        _ = Task.Run(() => _knownTopFolders = TopLevelFolders(_collectionRoot));
    }

    private bool IsReadOnly => _services.Session?.ReadOnly == true;

    /// <summary>Carretes, carpetas sin carrete, recuentos y primeras fotos de cada carpeta.</summary>
    public NegativesData Load()
    {
        IReadOnlyDictionary<string, int> counts = new Dictionary<string, int>();
        IReadOnlyDictionary<string, IReadOnlyList<long>> photos =
            new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);

        _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            counts = catalog.CountPhotosByTopLevelFolder();
            photos = catalog.GetFirstPhotoIdsByTopLevelFolder(4);
        });

        LinkSnapshot snapshot = NegativesLinker.Read(_collectionRoot, counts);
        return new NegativesData(CollectionName(), snapshot, counts.Values.Sum(), photos);
    }

    /// <summary>
    /// Aplica un lote del vigilante: los renombrados de primer nivel los sigue el carrete y las
    /// carpetas nuevas se sincronizan. En solo lectura no se toca nada. Devuelve los eventos.
    /// </summary>
    public IReadOnlyList<JsonObject> Apply(FolderChangeBatch batch)
    {
        var events = new List<JsonObject>();
        if (IsReadOnly)
            return events;

        string dataFile = Path.Combine(_collectionRoot, "_argos", "almendros", AlmendrosStore.DataFileName);
        if (!File.Exists(dataFile))
            return events;

        try
        {
            var renamedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool wroteData = false;

            foreach ((string oldPath, string newPath) in batch.Renamed)
            {
                if (oldPath.Contains('\\') || newPath.Contains('\\'))
                    continue;

                renamedTargets.Add(newPath);
                RollLink? before = FindRoll(oldPath);
                if (!NegativesLinker.FollowFolderRename(_collectionRoot, oldPath, newPath))
                    continue;

                wroteData = true;
                RollLink? after = before is null ? FindRoll(newPath) : FindRollById(before.Id);
                events.Add(NegativesHost.EventoEnlace(
                    "renombrado", after?.Id ?? before?.Id ?? string.Empty,
                    after?.Code ?? newPath, oldPath));
            }

            HashSet<string> currentFolders = TopLevelFolders(_collectionRoot);
            HashSet<string> knownFolders =
                _knownTopFolders ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _knownTopFolders = currentFolders;
            List<string> newTopFolders = currentFolders
                .Where(folder => !knownFolders.Contains(folder) && !renamedTargets.Contains(folder))
                .ToList();

            AlmendrosSyncResult sync = AlmendrosSync.SyncFromFolders(_collectionRoot);
            wroteData |= sync.Changed;

            foreach (string folder in newTopFolders)
            {
                RollLink? roll = FindRoll(folder);
                if (roll is null)
                    continue;

                bool created = sync.AddedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);
                events.Add(NegativesHost.EventoEnlace(
                    created ? "nuevo" : "enlazado", roll.Id, roll.Code));
            }

            if (wroteData)
                events.Insert(0, NegativesHost.EventoDatosCambiados());
            events.Add(NegativesHost.EventoEnlacesCambiados());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo seguir los cambios de negativos: {ex.Message}");
        }

        return events;
    }

    /// <summary>Carpetas de primer nivel de la colección; `_argos` no es un carrete.</summary>
    public static HashSet<string> TopLevelFolders(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !string.Equals(name, "_argos", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"No puedo leer las carpetas de '{root}': {ex.Message}");
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Nombre de la colección en los ajustes, o el de su carpeta.</summary>
    public string CollectionName()
    {
        string root = Path.GetFullPath(_collectionRoot);
        Argos.Core.Settings.CollectionEntry? entry = _services.Settings.Collections.FirstOrDefault(item =>
            string.Equals(Path.GetFullPath(item.Path), root, StringComparison.OrdinalIgnoreCase));
        return entry?.Name ?? Path.GetFileName(root);
    }

    private RollLink? FindRoll(string code) =>
        NegativesLinker.Read(_collectionRoot, NoPhotoCounts).Rolls
            .FirstOrDefault(roll => string.Equals(roll.Code.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase));

    private RollLink? FindRollById(string id) =>
        NegativesLinker.Read(_collectionRoot, NoPhotoCounts).Rolls.FirstOrDefault(roll => roll.Id == id);
}
