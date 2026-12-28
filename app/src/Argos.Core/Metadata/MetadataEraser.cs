using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Metadata;

/// <summary>Grupo de metadatos que se puede borrar de una foto.</summary>
public enum MetadataGroup
{
    /// <summary>Fecha de toma, en EXIF/XMP.</summary>
    Date,

    /// <summary>Latitud y longitud, en EXIF/XMP.</summary>
    Location,

    /// <summary>Estrellas, color y escoger; el fichero lo escribe la cola de metadatos.</summary>
    Rating,
}

/// <summary>Avance del borrado: fotos procesadas y total.</summary>
public sealed record MetadataEraseProgress(int Done, int Total);

/// <summary>Motivo por el que Fecha y Ubicación no se pueden borrar del fichero.</summary>
public enum MetadataEraseBlock
{
    /// <summary>El fichero admite el borrado.</summary>
    None,

    /// <summary>Es un RAW: el escáner lee del original, que nunca se toca.</summary>
    Raw,

    /// <summary>El formato no admite escritura de metadatos.</summary>
    Unwritable,
}

/// <summary>
/// Predicado único que comparten la vista y el borrado: qué fotos admiten borrar Fecha y Ubicación
/// del fichero. La valoración queda fuera porque la escribe la cola de metadatos.
/// </summary>
public static class MetadataEraseRules
{
    /// <summary>Devuelve el motivo por el que el fichero no admite borrar Fecha/Ubicación, o None.</summary>
    public static MetadataEraseBlock BlockFor(string fileName)
    {
        if (MediaFormats.IsRaw(fileName))
            return MetadataEraseBlock.Raw;
        return PhotoMetadataArgs.IsWritable(fileName) ? MetadataEraseBlock.None : MetadataEraseBlock.Unwritable;
    }
}

/// <summary>Resultado del borrado: fotos cambiadas, fallos y el primer motivo.</summary>
public sealed record MetadataEraseSummary(
    IReadOnlyList<long> ChangedPhotoIds, int Deleted, int Failed, string? FirstError);

/// <summary>
/// Borra de los ficheros y del catálogo los grupos de metadatos elegidos. El fichero se escribe
/// primero, con respaldo y la misma exclusión que la cola; el catálogo solo cambia si esa escritura
/// salió bien. Una foto que falla no detiene las demás.
/// </summary>
public sealed class MetadataEraser
{
    private readonly CollectionSession _session;
    private readonly MetadataSync _sync;

    /// <summary>Crea el borrado sobre una colección abierta y su escritor de metadatos.</summary>
    public MetadataEraser(CollectionSession session, MetadataSync sync)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
    }

    /// <summary>Borra los grupos indicados de las fotos; devuelve las que cambiaron y los fallos.</summary>
    public async Task<MetadataEraseSummary> EraseAsync(
        IReadOnlyCollection<long> photoIds, IReadOnlyCollection<MetadataGroup> groups,
        IProgress<MetadataEraseProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(photoIds);
        ArgumentNullException.ThrowIfNull(groups);

        long[] ids = photoIds.Distinct().ToArray();
        var selected = new HashSet<MetadataGroup>(groups);
        if (ids.Length == 0 || selected.Count == 0)
            return new MetadataEraseSummary(Array.Empty<long>(), 0, 0, null);

        if (_session.ReadOnly)
            return new MetadataEraseSummary(Array.Empty<long>(), 0, ids.Length, "La colección está en solo lectura.");

        IReadOnlyDictionary<long, Photo> photos;
        IReadOnlyDictionary<long, PhotoMetadataPresence> presence;
        lock (CatalogGate.Lock)
        {
            photos = _session.Db.Catalog.GetPhotosByIds(ids);
            presence = _session.Db.Catalog.GetMetadataPresence(ids);
        }

        var changed = new List<long>();
        var failed = 0;
        string? firstError = null;
        var done = 0;

        try
        {
            foreach (long id in ids)
            {
                ct.ThrowIfCancellationRequested();
                done++;

                if (!photos.TryGetValue(id, out Photo? photo) ||
                    !presence.TryGetValue(id, out PhotoMetadataPresence? state))
                {
                    progress?.Report(new MetadataEraseProgress(done, ids.Length));
                    continue;
                }

                // Fecha y ubicación solo se borran del fichero donde el escáner las volverá a
                // leer. Los RAW y los formatos sin escritura quedan fuera con su motivo.
                MetadataEraseBlock block = MetadataEraseRules.BlockFor(photo.FileName);
                bool clearDate = selected.Contains(MetadataGroup.Date) && state.HasDate
                    && block == MetadataEraseBlock.None;
                bool clearLocation = selected.Contains(MetadataGroup.Location) && state.HasLocation
                    && block == MetadataEraseBlock.None;
                bool clearRating = selected.Contains(MetadataGroup.Rating) && state.HasRating;
                if (!clearDate && !clearLocation && !clearRating)
                {
                    progress?.Report(new MetadataEraseProgress(done, ids.Length));
                    continue;
                }

                IReadOnlyList<string> args;
                if (clearDate || clearLocation)
                {
                    var fileGroups = new List<MetadataGroup>(2);
                    if (clearDate)
                        fileGroups.Add(MetadataGroup.Date);
                    if (clearLocation)
                        fileGroups.Add(MetadataGroup.Location);
                    args = MetadataEraseArgs.Build(photo,
                        RelPath.ToAbsolute(_session.RootPath, photo.RelPath), fileGroups);
                }
                else
                {
                    args = Array.Empty<string>();
                }

                if (args.Count > 0)
                {
                    string? error = await _sync.WriteTagsAsync(photo, args, ct).ConfigureAwait(false);
                    if (error is not null)
                    {
                        failed++;
                        firstError ??= $"{photo.FileName}: {error}";
                        progress?.Report(new MetadataEraseProgress(done, ids.Length));
                        continue;
                    }
                }

                try
                {
                    lock (CatalogGate.Lock)
                        _session.Db.Catalog.ClearMetadata(new[] { id }, clearDate, clearLocation, clearRating);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failed++;
                    firstError ??= $"{photo.FileName}: {ex.Message}";
                    progress?.Report(new MetadataEraseProgress(done, ids.Length));
                    continue;
                }

                changed.Add(id);
                progress?.Report(new MetadataEraseProgress(done, ids.Length));
            }
        }
        catch (OperationCanceledException)
        {
            // Lo ya borrado se devuelve para que la pantalla refresque esas fotos.
        }

        return new MetadataEraseSummary(changed, changed.Count, failed, firstError);
    }
}

/// <summary>Construye los argumentos de ExifTool que borran fecha y ubicación de una foto.</summary>
public static class MetadataEraseArgs
{
    /// <summary>
    /// Argumentos completos para borrar los grupos indicados. En un sidecar solo se tocan las
    /// etiquetas XMP; la valoración no lleva argumentos porque la escribe la cola de metadatos.
    /// Devuelve una lista vacía si no hay nada que escribir en el fichero.
    /// </summary>
    public static IReadOnlyList<string> Build(Photo photo, string photoAbsolutePath,
        IReadOnlyCollection<MetadataGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(photoAbsolutePath);
        ArgumentNullException.ThrowIfNull(groups);

        var selected = new HashSet<MetadataGroup>(groups);
        bool sidecar = PhotoMetadataArgs.IsSidecar(photo.FileName);
        var args = new List<string>
        {
            "-overwrite_original_in_place",
            "-P",
            "-charset", "filename=utf8",
            "-m",
            "-struct",
        };

        int firstTag = args.Count;
        if (selected.Contains(MetadataGroup.Date))
            AddDate(args, sidecar);
        if (selected.Contains(MetadataGroup.Location))
            AddLocation(args, sidecar);

        if (args.Count == firstTag)
            return Array.Empty<string>();

        args.Add(sidecar ? PhotoMetadataArgs.SidecarPath(photoAbsolutePath) : photoAbsolutePath);
        return args;
    }

    private static void AddDate(List<string> args, bool sidecar)
    {
        if (!sidecar)
            args.Add("-AllDates=");

        args.Add("-XMP-photoshop:DateCreated=");
        args.Add("-XMP-exif:DateTimeOriginal=");
        args.Add("-XMP-xmp:CreateDate=");

        if (!sidecar)
        {
            args.Add("-IPTC:DateCreated=");
            args.Add("-IPTC:TimeCreated=");
        }
    }

    private static void AddLocation(List<string> args, bool sidecar)
    {
        if (!sidecar)
            args.Add("-gps:all=");

        args.Add("-XMP-exif:GPS*=");
    }
}
