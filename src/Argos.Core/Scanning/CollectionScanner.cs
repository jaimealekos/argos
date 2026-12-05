using System.Diagnostics;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Scanning;

/// <summary>
/// Sincroniza `argos.db` con lo que hay en disco: altas, bajas, cambios y ficheros
/// movidos o renombrados, reconciliados por huella de contenido.
/// </summary>
public sealed class CollectionScanner
{
    private const int WriteBatchSize = 500;
    private const int MaxErrors = 200;
    private const int LocalProbeDegree = 4;
    private const int NetworkProbeDegree = 2;

    /// <summary>Ajuste con la versión del lector de RAW con la que se leyeron los RAW de la colección.</summary>
    private const string RawReaderSettingKey = "scan.rawReaderVersion";

    /// <summary>2: la fecha sale del DateTimeOriginal del propio RAW, no de su previa (tarea 45).</summary>
    private const string RawReaderVersion = "2";

    private readonly CollectionSession _session;

    /// <summary>Crea un escáner sobre una colección abierta.</summary>
    public CollectionScanner(CollectionSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Ids de fotos añadidas o modificadas, en lotes de hasta 500.</summary>
    public event EventHandler<IReadOnlyCollection<long>>? PhotosChanged;

    /// <summary>Escanea toda la colección.</summary>
    public Task<ScanReport> ScanAsync(IProgress<ScanProgress>? progress, CancellationToken ct) =>
        Task.Run(() => ScanCore(string.Empty, wholeCollection: true, progress, ct), ct);

    /// <summary>Escanea una subcarpeta y su contenido sin tocar el resto de la colección.</summary>
    public Task<ScanReport> ScanFolderAsync(string relFolder, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(relFolder);
        string scope = RelPath.Normalize(relFolder);
        return Task.Run(() => ScanCore(scope, wholeCollection: false, progress, ct), ct);
    }

    /// <summary>
    /// Busca las novedades de la colección sin escribir en el catálogo: sirve para preguntar antes
    /// de actualizar una colección de solo lectura. Solo lee la base y los ficheros.
    /// </summary>
    public Task<ScanChanges> DetectChangesAsync(CancellationToken ct) =>
        Task.Run(() => DetectChangesCore(ct), ct);

    /// <summary>
    /// Renombra una carpeta y todo lo que cuelga de ella en la base, conservando los ids de las
    /// fotos (y con ellos sus caras, estrellas, notas y grabaciones). Si la ruta nueva ya existe,
    /// las fotos que casan por nombre y tamaño conservan los datos de la vieja y la vieja se borra.
    /// Devuelve <c>true</c> si había algo que renombrar.
    /// </summary>
    public bool RenameFolder(string oldRelFolder, string newRelFolder)
    {
        ArgumentNullException.ThrowIfNull(oldRelFolder);
        ArgumentNullException.ThrowIfNull(newRelFolder);
        EnsureWritable();

        string oldPath = RelPath.Normalize(oldRelFolder);
        string newPath = RelPath.Normalize(newRelFolder);
        if (oldPath.Length == 0 || newPath.Length == 0)
            throw new ArgumentException("No se puede renombrar la raíz de la colección.");
        // Un cambio que solo afecta a mayúsculas sí se aplica: el disco manda.
        if (oldPath.Equals(newPath, StringComparison.Ordinal))
            return false;
        if (IsUnder(newPath, oldPath) || IsUnder(oldPath, newPath))
            throw new ArgumentException($"No puedo renombrar '{oldPath}' como '{newPath}': una está dentro de la otra.");

        var changedIds = new List<long>();
        lock (CatalogGate.Lock)
        {
            Catalog catalog = _session.Db.Catalog;
            IReadOnlyList<Folder> folders = catalog.GetFolders();
            Folder? oldRoot = folders.FirstOrDefault(folder => folder.RelPath.Equals(oldPath, StringComparison.Ordinal));
            if (oldRoot is null)
                return false;

            // Se renombran las filas existentes, no se crean nuevas: nota, lugar y portada viajan con ellas.
            List<Folder> oldFolders = folders
                .Where(folder => folder.Id == oldRoot.Id || IsUnder(folder.RelPath, oldPath))
                .OrderBy(folder => folder.RelPath.Length)
                .ThenBy(folder => folder.RelPath, StringComparer.Ordinal)
                .ToList();
            var oldFolderIds = oldFolders.Select(folder => folder.Id).ToHashSet();
            List<Folder> otherFolders = folders.Where(folder => !oldFolderIds.Contains(folder.Id)).ToList();

            IReadOnlyList<Photo> photos = catalog.GetPhotos();
            List<Photo> oldPhotos = photos
                .Where(photo => IsUnder(photo.RelPath, oldPath))
                .OrderBy(photo => photo.RelPath, StringComparer.Ordinal)
                .ToList();

            catalog.RunInTransaction(() =>
            {
                ResolvePhotoCollisions(catalog, photos, oldPhotos, oldPath, newPath);

                var finalIdByNewPath = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                var finalIdByOldFolder = new Dictionary<long, long>();
                var mergedSources = new List<Folder>();

                foreach (Folder folder in oldFolders)
                {
                    string newRel = folder.RelPath.Length == oldPath.Length
                        ? newPath
                        : newPath + folder.RelPath[oldPath.Length..];
                    string name = RelPath.FileName(newRel);
                    string parentRel = RelPath.Parent(newRel);
                    long? parentId = parentRel.Length > 0 && finalIdByNewPath.TryGetValue(parentRel, out long parentFinalId)
                        ? parentFinalId
                        : null;

                    Folder? target = otherFolders.FirstOrDefault(candidate =>
                        candidate.RelPath.Equals(newRel, StringComparison.OrdinalIgnoreCase));
                    if (target is null)
                    {
                        catalog.UpdateFolderPath(folder.Id, newRel, parentId, name);
                        finalIdByNewPath[newRel] = folder.Id;
                        finalIdByOldFolder[folder.Id] = folder.Id;
                        continue;
                    }

                    // La fila nueva ya existía (un escaneo anterior la dio de alta): se fusiona.
                    catalog.CopyFolderDetails(folder.Id, target.Id);
                    finalIdByNewPath[newRel] = target.Id;
                    finalIdByOldFolder[folder.Id] = target.Id;
                    mergedSources.Add(folder);
                }

                foreach (Photo photo in oldPhotos)
                {
                    string newRelPath = newPath + photo.RelPath[oldPath.Length..];
                    long folderId = finalIdByOldFolder.TryGetValue(photo.FolderId, out long finalId)
                        ? finalId
                        : catalog.EnsureFolder(RelPath.Parent(newRelPath));
                    catalog.MovePhoto(photo.Id, folderId, newRelPath, RelPath.FileName(newRelPath));
                    changedIds.Add(photo.Id);
                }

                // Las filas viejas fusionadas tienen que quedar vacías o el lote se deshace entero.
                foreach (Folder merged in mergedSources.OrderByDescending(folder => folder.RelPath.Length))
                {
                    if (!catalog.TryDeleteFolderIfEmpty(merged.Id))
                    {
                        throw new InvalidOperationException(
                            $"No puedo fusionar la carpeta '{merged.RelPath}': todavía tiene fotos o subcarpetas.");
                    }
                }
            });
        }

        RaisePhotosChanged(changedIds);
        return true;
    }

    /// <summary>
    /// Borra las fotos que ya ocupan la ruta destino de una foto de la carpeta renombrada: en el
    /// disco manda la foto renombrada y una fila que ya no está en su ruta no debe romper el movimiento.
    /// </summary>
    private static void ResolvePhotoCollisions(Catalog catalog, IReadOnlyList<Photo> photos,
        IReadOnlyList<Photo> oldPhotos, string oldPath, string newPath)
    {
        var oldIds = oldPhotos.Select(photo => photo.Id).ToHashSet();
        var targetPaths = new HashSet<string>(
            oldPhotos.Select(photo => newPath + photo.RelPath[oldPath.Length..]),
            StringComparer.OrdinalIgnoreCase);
        foreach (Photo occupant in photos)
        {
            if (!oldIds.Contains(occupant.Id) && targetPaths.Contains(occupant.RelPath))
                catalog.DeletePhoto(occupant.Id);
        }
    }

    /// <summary>
    /// Da de baja una carpeta desaparecida: sus fotos y las de sus subcarpetas pasan a ausentes,
    /// sin borrar datos. Devuelve cuántas fotos ha marcado.
    /// </summary>
    public int MarkFolderMissing(string relFolder)
    {
        ArgumentNullException.ThrowIfNull(relFolder);
        EnsureWritable();

        string path = RelPath.Normalize(relFolder);
        if (path.Length == 0)
            throw new ArgumentException("La raíz de la colección no se da de baja como una carpeta.");

        var ids = new List<long>();
        lock (CatalogGate.Lock)
        {
            Catalog catalog = _session.Db.Catalog;
            foreach (Photo photo in catalog.GetPhotos())
            {
                if (!photo.Missing && IsUnder(photo.RelPath, path))
                    ids.Add(photo.Id);
            }

            if (ids.Count == 0)
                return 0;

            catalog.RunInTransaction(() =>
            {
                foreach (long id in ids)
                    catalog.SetMissing(id, true);
            });
        }

        return ids.Count;
    }

    /// <summary>
    /// Borra de abajo arriba las carpetas vacías. Antes de borrar una que se quedó vacía porque un
    /// renombrado movió todas sus fotos a una sola carpeta nueva, le pasa su nota, su lugar y su
    /// portada (primero los hijos, para que el padre pueda quedar vacío en la vuelta siguiente).
    /// </summary>
    private static void TransferFolderDetailsAndPrune(Catalog catalog, Dictionary<long, HashSet<long>> moves)
    {
        bool removed;
        do
        {
            removed = false;
            IReadOnlyList<Folder> folders = catalog.GetFolders();
            var byId = folders.ToDictionary(folder => folder.Id);
            IReadOnlyDictionary<long, int> photoCounts = catalog.CountAllPhotosPerFolder();
            var childCounts = folders
                .Where(folder => folder.ParentId is not null)
                .GroupBy(folder => folder.ParentId!.Value)
                .ToDictionary(group => group.Key, group => group.Count());

            foreach (Folder folder in folders.OrderByDescending(folder => folder.RelPath.Length))
            {
                if (folder.RelPath.Length == 0)
                    continue;
                if (photoCounts.ContainsKey(folder.Id) || childCounts.ContainsKey(folder.Id))
                    continue;

                if (moves.TryGetValue(folder.Id, out HashSet<long>? destinations) && destinations.Count == 1)
                {
                    long destination = destinations.Single();
                    if (destination != folder.Id && byId.ContainsKey(destination))
                        catalog.CopyFolderDetails(folder.Id, destination);
                }

                if (catalog.TryDeleteFolderIfEmpty(folder.Id))
                    removed = true;
            }
        }
        while (removed);
    }

    private void EnsureWritable()
    {
        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "modo de solo lectura");
    }

    private ScanChanges DetectChangesCore(CancellationToken ct)
    {
        Catalog catalog = _session.Db.Catalog;
        string root = _session.RootPath;

        ScanRules rules;
        Dictionary<string, Photo> photoByPath;
        lock (CatalogGate.Lock)
        {
            rules = ScanRules.FromCatalog(catalog);
            photoByPath = LoadPhotos(catalog);
        }

        Traversal traversal = Traverse(root, string.Empty, rules, null, ct);
        var seenPaths = new HashSet<string>(traversal.Files.Select(file => file.RelPath), StringComparer.OrdinalIgnoreCase);
        List<Photo> missingCandidates = FindMissingCandidates(photoByPath, seenPaths, traversal.Unreachable,
            wholeCollection: true, scopeRelFolder: string.Empty);
        Dictionary<string, Queue<Photo>> donorByHash = BuildDonorIndex(missingCandidates, photoByPath, seenPaths);

        bool reprobeRaw;
        lock (CatalogGate.Lock)
            reprobeRaw = catalog.GetSetting(RawReaderSettingKey) != RawReaderVersion;
        var (jobs, _) = ClassifyFiles(traversal.Files, photoByPath, reprobeRaw);

        List<ProbeOutcome> outcomes = ProbeAll(root, jobs, ct);
        var matchedMissing = new HashSet<long>();
        int added = 0;
        int updated = 0;
        int moved = 0;
        int failed = traversal.Failed;

        foreach (ProbeOutcome outcome in outcomes)
        {
            ct.ThrowIfCancellationRequested();
            if (outcome.Error is not null)
            {
                failed++;
                continue;
            }

            string hash = outcome.Hash!;
            if (outcome.Job.Existing is not null)
            {
                updated++;
            }
            else if (donorByHash.TryGetValue(hash, out Queue<Photo>? donors) && donors.Count > 0)
            {
                matchedMissing.Add(donors.Dequeue().Id);
                moved++;
            }
            else
            {
                added++;
            }
        }

        int missing = missingCandidates.Count(photo => !matchedMissing.Contains(photo.Id));
        return new ScanChanges(added, updated, moved, missing, failed);
    }

    private ScanReport ScanCore(string scopeRelFolder, bool wholeCollection, IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "modo de solo lectura");

        // El escaneo no es una edición del usuario: no debe llenar la cola de metadatos.
        using var suspendMetadata = _session.Db.SuspendMetadataTracking();
        var stopwatch = Stopwatch.StartNew();
        Catalog catalog = _session.Db.Catalog;
        string root = _session.RootPath;

        // La conexión del catálogo no es segura entre hilos: cada acceso va bajo CatalogGate; el
        // recorrido y la lectura de ficheros, que son lo lento, quedan fuera.
        ScanRules rules;
        Dictionary<string, Photo> photoByPath;
        lock (CatalogGate.Lock)
        {
            rules = ScanRules.FromCatalog(catalog);
            photoByPath = LoadPhotos(catalog);
        }

        Traversal traversal = Traverse(root, scopeRelFolder, rules, progress, ct);
        Dictionary<string, long> folderIds;
        lock (CatalogGate.Lock)
            folderIds = EnsureFolders(catalog, traversal.Files);

        var seenPaths = new HashSet<string>(traversal.Files.Select(file => file.RelPath), StringComparer.OrdinalIgnoreCase);
        List<Photo> missingCandidates = FindMissingCandidates(photoByPath, seenPaths, traversal.Unreachable,
            wholeCollection, scopeRelFolder);
        Dictionary<string, Queue<Photo>> donorByHash = BuildDonorIndex(missingCandidates, photoByPath, seenPaths);

        // Un lector de RAW más nuevo relee una vez todos los RAW aunque no hayan cambiado.
        bool reprobeRaw;
        lock (CatalogGate.Lock)
            reprobeRaw = wholeCollection && catalog.GetSetting(RawReaderSettingKey) != RawReaderVersion;
        (List<ProbeJob> jobs, int unchanged) = ClassifyFiles(traversal.Files, photoByPath, reprobeRaw);

        // Se procesa por tandas: leer cabeceras+huella, reconciliar, escribir en su transacción y
        // avisar de progreso y de fotos cambiadas. Así la interfaz ve fotos mientras el escaneo
        // sigue (antes no se escribía nada hasta haber leído todos los ficheros).
        var totals = new ReconcileTotals(traversal.Failed, traversal.Errors);
        var matchedMissing = new HashSet<long>();
        // Carpeta vieja → carpetas nuevas que han recibido sus fotos movidas por huella.
        var folderMoves = new Dictionary<long, HashSet<long>>();

        for (int start = 0; start < jobs.Count; start += WriteBatchSize)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(WriteBatchSize, jobs.Count - start);
            List<ProbeJob> batch = jobs.GetRange(start, count);
            List<ProbeOutcome> outcomes = ProbeAll(root, batch, ct);
            List<WriteOp> writes = ReconcileBatch(outcomes, folderIds, donorByHash, matchedMissing, totals, folderMoves);
            ApplyWrites(catalog, writes, ct);
            progress?.Report(new ScanProgress(traversal.Seen, Processed(unchanged, totals), null));
        }

        // Las bajas van al final, como antes: requieren saber qué donantes ha consumido el alta.
        var missingWrites = new List<WriteOp>();
        int markedMissing = AppendMissingWrites(missingWrites, missingCandidates, matchedMissing);
        ApplyWrites(catalog, missingWrites, ct);

        // Una carpeta que se ha quedado sin fotos ni subcarpetas (p. ej. la vieja de un renombrado)
        // desaparece del árbol: era la causa de las carpetas con 0 fotos que nadie daba de baja.
        // Antes de borrarla se pasan a la carpeta nueva su nota, su lugar y su portada.
        lock (CatalogGate.Lock)
            TransferFolderDetailsAndPrune(catalog, folderMoves);

        if (reprobeRaw)
        {
            lock (CatalogGate.Lock)
                catalog.SetSetting(RawReaderSettingKey, RawReaderVersion);
        }

        int processed = Processed(unchanged, totals);
        progress?.Report(new ScanProgress(traversal.Seen, processed, null));

        return BuildReport(totals, markedMissing, unchanged, stopwatch.Elapsed);
    }

    private static int Processed(int unchanged, ReconcileTotals totals) =>
        unchanged + totals.Added + totals.Updated + totals.Moved + totals.Failed;

    // ---------------------------------------------------------------- Clasificación

    private static Dictionary<string, Photo> LoadPhotos(Catalog catalog)
    {
        var photoByPath = new Dictionary<string, Photo>(StringComparer.OrdinalIgnoreCase);
        foreach (Photo photo in catalog.GetPhotos())
            photoByPath[photo.RelPath] = photo;
        return photoByPath;
    }

    /// <summary>Solo se crean carpetas para las que contienen ficheros candidatos (y sus padres).</summary>
    private static Dictionary<string, long> EnsureFolders(Catalog catalog, IReadOnlyList<SeenFile> files)
    {
        var folderRelPaths = files.Select(file => file.FolderRel)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var folderIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        catalog.RunInTransaction(() =>
        {
            foreach (string rel in folderRelPaths)
                folderIds[rel] = catalog.EnsureFolder(rel);
        });
        return folderIds;
    }

    private static (List<ProbeJob> Jobs, int Unchanged) ClassifyFiles(IReadOnlyList<SeenFile> files,
        Dictionary<string, Photo> photoByPath, bool reprobeRaw)
    {
        var jobs = new List<ProbeJob>();
        int unchanged = 0;
        foreach (SeenFile file in files)
        {
            if (photoByPath.TryGetValue(file.RelPath, out Photo? existing))
            {
                bool same = !existing.Missing && existing.Size == file.Size && existing.MtimeUtc == file.Mtime;
                if (same && !(reprobeRaw && MediaFormats.IsRaw(file.RelPath)))
                {
                    unchanged++;
                    continue;
                }
                jobs.Add(new ProbeJob(file, existing));
            }
            else
            {
                jobs.Add(new ProbeJob(file, null));
            }
        }
        return (jobs, unchanged);
    }

    private static List<Photo> FindMissingCandidates(Dictionary<string, Photo> photoByPath, HashSet<string> seenPaths,
        IReadOnlyList<string> unreachable, bool wholeCollection, string scopeRelFolder)
    {
        var candidates = new List<Photo>();
        foreach (Photo photo in photoByPath.Values)
        {
            if (photo.Missing || seenPaths.Contains(photo.RelPath))
                continue;
            if (!wholeCollection && scopeRelFolder.Length > 0 && !IsUnder(photo.RelPath, scopeRelFolder))
                continue;
            if (IsUnreachable(photo.RelPath, unreachable))
                continue;
            candidates.Add(photo);
        }
        return candidates;
    }

    private static Dictionary<string, Queue<Photo>> BuildDonorIndex(IReadOnlyList<Photo> missingCandidates,
        Dictionary<string, Photo> photoByPath, HashSet<string> seenPaths)
    {
        var donorByHash = new Dictionary<string, Queue<Photo>>(StringComparer.Ordinal);
        foreach (Photo photo in missingCandidates)
            EnqueueByHash(donorByHash, photo);
        foreach (Photo photo in photoByPath.Values)
        {
            if (photo.Missing && !seenPaths.Contains(photo.RelPath))
                EnqueueByHash(donorByHash, photo);
        }
        return donorByHash;
    }

    // ---------------------------------------------------------------- Reconciliación

    private static List<WriteOp> ReconcileBatch(IReadOnlyList<ProbeOutcome> outcomes,
        Dictionary<string, long> folderIds, Dictionary<string, Queue<Photo>> donorByHash,
        HashSet<long> matchedMissing, ReconcileTotals totals,
        Dictionary<long, HashSet<long>> folderMoves)
    {
        var writes = new List<WriteOp>(outcomes.Count);

        foreach (ProbeOutcome outcome in outcomes)
        {
            if (outcome.Error is not null)
            {
                totals.Failed++;
                AddError(totals.Errors, outcome.Job.File.RelPath, outcome.Error);
                continue;
            }

            ImageInfo info = outcome.Info!;
            string hash = outcome.Hash!;
            SeenFile file = outcome.Job.File;

            if (outcome.Job.Existing is Photo existing)
            {
                writes.Add(new UpdateOp(existing.Id, ToFileInfo(file, info, hash)));
                totals.Updated++;
            }
            else if (donorByHash.TryGetValue(hash, out Queue<Photo>? donors) && donors.Count > 0)
            {
                Photo donor = donors.Dequeue();
                matchedMissing.Add(donor.Id);
                long destination = folderIds[file.FolderRel];
                if (donor.FolderId != destination)
                {
                    if (!folderMoves.TryGetValue(donor.FolderId, out HashSet<long>? destinations))
                    {
                        destinations = new HashSet<long>();
                        folderMoves[donor.FolderId] = destinations;
                    }
                    destinations.Add(destination);
                }
                writes.Add(new MoveOp(donor.Id, destination, file.RelPath, file.FileName));
                totals.Moved++;
            }
            else
            {
                long folderId = folderIds[file.FolderRel];
                writes.Add(new InsertOp(folderId, new NewPhoto(folderId, file.FileName, file.RelPath, file.Size,
                    file.Mtime, hash, info.Width, info.Height, info.Orientation, info.Taken)));
                totals.Added++;
            }
        }

        return writes;
    }

    private static int AppendMissingWrites(List<WriteOp> writes, IReadOnlyList<Photo> missingCandidates,
        HashSet<long> matchedMissing)
    {
        int marked = 0;
        foreach (Photo photo in missingCandidates)
        {
            if (matchedMissing.Contains(photo.Id))
                continue;
            writes.Add(new MissingOp(photo.Id));
            marked++;
        }
        return marked;
    }

    // ---------------------------------------------------------------- Recorrido

    private static Traversal Traverse(string root, string scope, ScanRules rules, IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        var files = new List<SeenFile>();
        var errors = new List<(string RelPath, string Reason)>();
        var unreachable = new List<string>();
        int failed = 0;
        int seen = 0;

        // IgnoreInaccessible=false a propósito: una carpeta denegada debe avisar y no
        // parecer vacía, o todas sus fotos se marcarían como ausentes.
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };

        var pending = new Stack<string>();
        pending.Push(scope);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string folder = pending.Pop();
            string absolute = RelPath.ToAbsolute(root, folder);

            string[] entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(absolute, "*", options).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // Si la raíz del recorrido no es accesible, el escaneo falla sin marcar nada:
                // una unidad de red caída no debe convertirse en una colección de bajas.
                if (string.Equals(folder, scope, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"No puedo recorrer la carpeta '{absolute}': {ex.Message}", ex);

                failed++;
                AddError(errors, folder, ex.Message);
                unreachable.Add(folder);
                progress?.Report(new ScanProgress(seen, 0, folder));
                continue;
            }

            foreach (string entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetFileName(entry);

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    string entryPath = RelPath.Normalize(folder.Length == 0 ? name : folder + "/" + name);
                    AddError(errors, entryPath, ex.Message);
                    unreachable.Add(entryPath);
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (rules.IsIgnoredFolder(name))
                        continue;
                    pending.Push(folder.Length == 0 ? name : folder + "/" + name);
                    continue;
                }

                if (!rules.IsCandidateFile(name))
                    continue;

                string relPath = RelPath.Normalize(folder.Length == 0 ? name : folder + "/" + name);
                seen++;
                try
                {
                    var info = new FileInfo(entry);
                    files.Add(new SeenFile(relPath, folder, name, info.Length, MtimeSeconds(info.LastWriteTimeUtc)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    AddError(errors, relPath, ex.Message);
                }
            }

            progress?.Report(new ScanProgress(seen, 0, folder));
        }

        return new Traversal(files, seen, failed, errors, unreachable);
    }

    // ---------------------------------------------------------------- Lectura de cabeceras y huellas

    private static List<ProbeOutcome> ProbeAll(string root, IReadOnlyList<ProbeJob> jobs, CancellationToken ct)
    {
        var outcomes = new ProbeOutcome[jobs.Count];
        int degree = DriveKind.IsNetwork(root) ? NetworkProbeDegree : LocalProbeDegree;

        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct }, index =>
        {
            ProbeJob job = jobs[index];
            string full = RelPath.ToAbsolute(root, job.File.RelPath);
            try
            {
                ImageInfo info = ImageProbe.Read(full);
                string hash = ContentHash.Compute(full);
                outcomes[index] = new ProbeOutcome(job, info, hash, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                outcomes[index] = new ProbeOutcome(job, null, null, ex.Message);
            }
        });

        return outcomes.ToList();
    }

    // ---------------------------------------------------------------- Escrituras por lotes

    private void ApplyWrites(Catalog catalog, IReadOnlyList<WriteOp> writes, CancellationToken ct)
    {
        for (int start = 0; start < writes.Count; start += WriteBatchSize)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(WriteBatchSize, writes.Count - start);
            var changedIds = new List<long>(count);

            lock (CatalogGate.Lock)
            {
                catalog.RunInTransaction(() =>
                {
                    for (int index = start; index < start + count; index++)
                    {
                        switch (writes[index])
                        {
                            case UpdateOp update:
                                catalog.UpdatePhotoFile(update.Id, update.Info);
                                changedIds.Add(update.Id);
                                break;
                            case MoveOp move:
                                catalog.MovePhoto(move.Id, move.FolderId, move.RelPath, move.FileName);
                                changedIds.Add(move.Id);
                                break;
                            case InsertOp insert:
                                changedIds.Add(catalog.InsertPhoto(insert.Photo));
                                break;
                            case MissingOp missing:
                                catalog.SetMissing(missing.Id, true);
                                break;
                        }
                    }
                });
            }

            RaisePhotosChanged(changedIds);
        }
    }

    private void RaisePhotosChanged(IReadOnlyCollection<long> ids)
    {
        if (ids.Count > 0)
            PhotosChanged?.Invoke(this, ids);
    }

    // ---------------------------------------------------------------- Informe

    private static ScanReport BuildReport(ReconcileTotals totals, int markedMissing, int unchanged,
        TimeSpan elapsed) =>
        new(totals.Added, totals.Updated, totals.Moved, markedMissing, unchanged,
            totals.Failed, TrimErrors(totals.Errors), elapsed);

    // ---------------------------------------------------------------- Utilidades

    private static PhotoFileInfo ToFileInfo(SeenFile file, ImageInfo info, string hash) =>
        new(file.Size, file.Mtime, hash, info.Width, info.Height, info.Orientation, info.Taken);

    private static bool IsUnder(string relPath, string folder) =>
        relPath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnreachable(string relPath, IReadOnlyList<string> unreachable)
    {
        foreach (string path in unreachable)
        {
            if (relPath.Equals(path, StringComparison.OrdinalIgnoreCase) || IsUnder(relPath, path))
                return true;
        }
        return false;
    }

    private static void EnqueueByHash(Dictionary<string, Queue<Photo>> map, Photo photo)
    {
        if (!map.TryGetValue(photo.ContentHash, out Queue<Photo>? queue))
        {
            queue = new Queue<Photo>();
            map[photo.ContentHash] = queue;
        }
        queue.Enqueue(photo);
    }

    private static long MtimeSeconds(DateTime utc) => utc.Ticks / TimeSpan.TicksPerSecond;

    private static void AddError(List<(string RelPath, string Reason)> errors, string relPath, string reason)
    {
        if (errors.Count < MaxErrors)
            errors.Add((relPath, reason));
    }

    private static IReadOnlyList<string> TrimErrors(List<(string RelPath, string Reason)> errors) =>
        errors.Take(MaxErrors).Select(error => $"{error.RelPath}: {error.Reason}").ToArray();

    // ---------------------------------------------------------------- Tipos internos

    private sealed record Traversal(List<SeenFile> Files, int Seen, int Failed,
        List<(string RelPath, string Reason)> Errors, List<string> Unreachable);

    private readonly record struct SeenFile(string RelPath, string FolderRel, string FileName, long Size, long Mtime);

    private sealed record ProbeJob(SeenFile File, Photo? Existing);

    private sealed record ProbeOutcome(ProbeJob Job, ImageInfo? Info, string? Hash, string? Error);

    /// <summary>Acumula altas, cambios, movidos y fallos a lo largo de las tandas.</summary>
    private sealed class ReconcileTotals
    {
        public ReconcileTotals(int failed, List<(string RelPath, string Reason)> errors)
        {
            Failed = failed;
            Errors = errors;
        }

        public int Added;
        public int Updated;
        public int Moved;
        public int Failed;
        public List<(string RelPath, string Reason)> Errors { get; }
    }

    private abstract record WriteOp;

    private sealed record UpdateOp(long Id, PhotoFileInfo Info) : WriteOp;

    private sealed record MoveOp(long Id, long FolderId, string RelPath, string FileName) : WriteOp;

    private sealed record InsertOp(long FolderId, NewPhoto Photo) : WriteOp;

    private sealed record MissingOp(long Id) : WriteOp;
}
