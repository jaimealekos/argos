using System.IO;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Settings;
using Argos.Core.Storage;

namespace Argos.App.Negatives;

/// <summary>
/// Acceso compartido a los carretes de una colección de negativos (propuestas 23–35). Se refresca
/// al abrir la colección, tras cada lote del vigilante y tras cada escritura de <c>almendros.json</c>.
/// </summary>
public sealed class NegativesService
{
    private static readonly IReadOnlyDictionary<string, int> NoPhotoCounts =
        new Dictionary<string, int>();

    private readonly AppServices _services;
    private readonly string _collectionRoot;
    private LinkSnapshot _snapshot = new([], [], []);

    /// <summary>Crea el servicio de una colección abierta.</summary>
    public NegativesService(AppServices services, string collectionRoot)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _collectionRoot = Path.GetFullPath(collectionRoot ?? throw new ArgumentNullException(nameof(collectionRoot)));
    }

    /// <summary>Última lectura de los carretes; vacía al principio.</summary>
    public LinkSnapshot Snapshot => _snapshot;

    /// <summary>Se dispara en el hilo de interfaz cuando la instantánea ha cambiado.</summary>
    public event EventHandler? Changed;

    /// <summary>La página Negativos ya puede recibir el texto de la caja de búsqueda.</summary>
    public Action<string>? SearchSink { get; set; }

    /// <summary>Relee los carretes sin bloquear el hilo de interfaz y avisa con <see cref="Changed"/>.</summary>
    public async Task RefreshAsync()
    {
        LinkSnapshot snapshot = await Task.Run(() => NegativesLinker.Read(_collectionRoot, Counts()))
            .ConfigureAwait(false);
        _snapshot = snapshot;
        _services.Post(() => Changed?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Carrete de la carpeta de primer nivel que contiene la ruta indicada.</summary>
    public RollLink? RollForFolder(string folderRelPath)
    {
        string? top = TopLevelFolder(folderRelPath);
        if (top is null)
            return null;

        foreach (RollLink roll in _snapshot.Rolls)
        {
            if (roll.FolderRelPath is not null &&
                string.Equals(roll.FolderRelPath.Trim(), top, StringComparison.OrdinalIgnoreCase))
            {
                return roll;
            }
        }

        return null;
    }

    /// <summary>Carrete de la carpeta de una foto, o null si no está en uno.</summary>
    public RollLink? RollForPhoto(long photoId)
    {
        string? relPath = _services.TryWithDatabase(session =>
            session.Db.Catalog.GetPhoto(photoId)?.RelPath);
        return relPath is null ? null : RollForPhotoPath(relPath);
    }

    /// <summary>Carrete de la carpeta de una foto a partir de su ruta relativa.</summary>
    public RollLink? RollForPhotoPath(string relPath) =>
        RollForFolder(RelPath.Parent(RelPath.Normalize(relPath)));

    /// <summary>Portada del carrete: la elegida a mano o la primera foto natural.</summary>
    public long? CoverPhotoId(RollLink roll)
    {
        if (roll?.FolderRelPath is null)
            return null;

        return _services.TryWithDatabase<long?>(session =>
        {
            Folder? folder = session.Db.Catalog.GetFolder(roll.FolderRelPath);
            return folder is null ? null : session.Db.Catalog.GetEffectiveCover(folder.Id);
        });
    }

    /// <summary>Va a Negativos y abre la ficha del carrete.</summary>
    public void OpenRoll(string rollId)
    {
        if (string.IsNullOrWhiteSpace(rollId))
            return;
        _services.Navigation.ToNegatives(rollId);
    }

    /// <summary>Manda el texto que se escribe en la caja de búsqueda a la página Negativos.</summary>
    public void SendSearch(string text) => SearchSink?.Invoke(text ?? string.Empty);

    /// <summary>Carretes y carpetas con sus recuentos, como los espera la página.</summary>
    public NegativesData Load()
    {
        IReadOnlyDictionary<string, int> counts = new Dictionary<string, int>();
        IReadOnlyDictionary<string, IReadOnlyList<long>> photos =
            new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);

        _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            counts = catalog.CountPhotosByTopLevelFolder();
            photos = WithCoverFirst(catalog, catalog.GetFirstPhotoIdsByTopLevelFolder(4));
        });

        LinkSnapshot snapshot = NegativesLinker.Read(_collectionRoot, counts);
        _snapshot = snapshot;
        return new NegativesData(CollectionName(), snapshot, counts.Values.Sum(), photos);
    }

    /// <summary>Nombre de la colección en los ajustes, o el de su carpeta.</summary>
    public string CollectionName()
    {
        CollectionEntry? entry = _services.Settings.Collections.FirstOrDefault(item =>
            string.Equals(Path.GetFullPath(item.Path), _collectionRoot, StringComparison.OrdinalIgnoreCase));
        return entry?.Name ?? Path.GetFileName(_collectionRoot);
    }

    /// <summary>Pone delante la portada elegida (o la primera natural) de cada carpeta de primer nivel.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<long>> WithCoverFirst(
        Catalog catalog, IReadOnlyDictionary<string, IReadOnlyList<long>> photos)
    {
        var result = new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IReadOnlyList<long>> pair in photos)
        {
            Folder? folder = catalog.GetFolder(pair.Key);
            long? cover = folder is null ? null : catalog.GetEffectiveCover(folder.Id);
            if (cover is not long coverId || folder is null)
            {
                result[pair.Key] = pair.Value;
                continue;
            }

            var ordered = new List<long> { coverId };
            foreach (long id in pair.Value)
            {
                if (id != coverId && ordered.Count < 4)
                    ordered.Add(id);
            }

            result[pair.Key] = ordered;
        }

        return result;
    }

    private IReadOnlyDictionary<string, int> Counts() =>
        _services.TryWithDatabase(session => session.Db.Catalog.CountPhotosByTopLevelFolder())
        ?? NoPhotoCounts;

    private static string? TopLevelFolder(string? folderRelPath)
    {
        if (string.IsNullOrWhiteSpace(folderRelPath))
            return null;

        string normalized = folderRelPath.Replace('\\', '/').Trim().Trim('/');
        if (normalized.Length == 0)
            return null;

        int slash = normalized.IndexOf('/');
        return slash < 0 ? normalized : normalized[..slash];
    }
}
