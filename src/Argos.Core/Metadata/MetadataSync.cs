using System.IO;
using Argos.Core.Collections;
using Argos.Core.Export;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Metadata;

/// <summary>Avance de la escritura de metadatos: procesadas, total y fallidas.</summary>
public sealed record SyncProgress(int Done, int Total, int Failed);

/// <summary>
/// Escribe en su fichero cada foto pendiente de la cola `metadata_dirty`, con el estado actual
/// de la base, y saca la foto de la cola. Los fallos se reintentan en pasadas posteriores.
/// </summary>
public sealed class MetadataSync
{
    private const int BatchSize = 20;
    private const string UnsupportedFormat = "formato sin escritura de metadatos";

    private readonly CollectionSession _session;
    private readonly IExifTool _exifTool;
    private readonly MetadataBackup _backup;

    /// <summary>Crea la sincronización sobre una colección abierta.</summary>
    public MetadataSync(CollectionSession session, IExifTool exifTool, MetadataBackup backup)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _exifTool = exifTool ?? throw new ArgumentNullException(nameof(exifTool));
        _backup = backup ?? throw new ArgumentNullException(nameof(backup));
    }

    /// <summary>Se dispara con cada foto procesada.</summary>
    public event EventHandler<SyncProgress>? ProgressChanged;

    /// <summary>
    /// Escribe todas las fotos pendientes de una pasada. No repite una foto en la misma pasada.
    /// <paramref name="ct"/> para entre una foto y la siguiente; solo <paramref name="abort"/> corta
    /// una escritura en curso, que podría dejar el original a medias.
    /// </summary>
    public async Task<SyncProgress> RunOnceAsync(IProgress<SyncProgress>? progress, CancellationToken ct,
        CancellationToken abort = default)
    {
        if (_session.ReadOnly)
            return new SyncProgress(0, PendingCount(), 0);

        IReadOnlyList<(long PhotoId, long Rev)> pending;
        lock (CatalogGate.Lock)
            pending = _session.Db.Catalog.GetMetadataDirtyBatch(int.MaxValue);

        int total = pending.Count;
        int done = 0;
        int failed = 0;

        for (int start = 0; start < pending.Count; start += BatchSize)
        {
            ct.ThrowIfCancellationRequested();
            int count = Math.Min(BatchSize, pending.Count - start);
            var batch = new List<DirtyPhoto>(count);

            lock (CatalogGate.Lock)
            {
                for (int index = start; index < start + count; index++)
                {
                    (long photoId, long rev) = pending[index];
                    Photo? photo = _session.Db.Catalog.GetPhoto(photoId);
                    if (photo is null)
                    {
                        _session.Db.Catalog.CompleteMetadata(photoId, rev);
                        continue;
                    }

                    batch.Add(new DirtyPhoto(photo, rev, ExportSupport.ConfirmedPeople(_session, photoId),
                        PlaceLevels(photo)));
                }
            }

            foreach (DirtyPhoto item in batch)
            {
                ct.ThrowIfCancellationRequested();
                bool success = await TryWriteAsync(item, abort).ConfigureAwait(false);
                done++;
                if (!success)
                    failed++;

                var snapshot = new SyncProgress(done, total, failed);
                progress?.Report(snapshot);
                ProgressChanged?.Invoke(this, snapshot);
            }
        }

        var final = new SyncProgress(done, total, failed);
        if (pending.Count == 0)
        {
            progress?.Report(final);
            ProgressChanged?.Invoke(this, final);
        }
        return final;
    }

    /// <summary>Filas de `metadata_dirty` que aún se reintentan (intentos menores que 5).</summary>
    public int PendingCount()
    {
        lock (CatalogGate.Lock)
            return _session.Db.Catalog.GetMetadataDirtyCount();
    }

    /// <summary>Niveles del lugar de una foto, de la raíz al más concreto. Se llama bajo el bloqueo.</summary>
    private IReadOnlyList<string> PlaceLevels(Photo photo)
    {
        if (photo.PlaceId is not long placeId)
            return Array.Empty<string>();

        return _session.Db.Catalog.PlacePath(placeId).Split(" › ", StringSplitOptions.None);
    }

    /// <summary>
    /// Escribe unas etiquetas ya construidas en el fichero de una foto, con respaldo y actualización
    /// de tamaño, fecha y hash. No toca la cola `metadata_dirty`. Devuelve el error por foto, o
    /// null si se escribió.
    /// </summary>
    public async Task<string?> WriteTagsAsync(Photo photo, IReadOnlyList<string> args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(args);

        try
        {
            await WriteFileAsync(photo, args, ct).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ExifToolException ex)
        {
            // La orden completa va al log; a la persona, solo lo que dijo ExifTool (tarea 133).
            System.Diagnostics.Trace.TraceWarning(ex.Message);
            return ex.Reason;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex.Message;
        }
    }

    private async Task<bool> TryWriteAsync(DirtyPhoto item, CancellationToken ct)
    {
        Photo photo = item.Photo;
        if (!PhotoMetadataArgs.IsWritable(photo.FileName))
        {
            lock (CatalogGate.Lock)
                _session.Db.Catalog.RejectMetadata(photo.Id, UnsupportedFormat);
            return false;
        }

        try
        {
            string absolute = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
            await WriteFileAsync(photo, PhotoMetadataArgs.Build(photo, item.Regions, item.PlaceLevels, absolute), ct)
                .ConfigureAwait(false);

            lock (CatalogGate.Lock)
                _session.Db.Catalog.CompleteMetadata(photo.Id, item.Rev);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (CatalogGate.Lock)
                _session.Db.Catalog.FailMetadata(photo.Id, ex.Message);
            return false;
        }
    }

    private async Task WriteFileAsync(Photo photo, IReadOnlyList<string> args, CancellationToken ct)
    {
        await MetadataWriteGate.Lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _backup.EnsureBackupAsync(photo, ct).ConfigureAwait(false);

            string absolute = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
            if (PhotoMetadataArgs.IsSidecar(photo.FileName))
                await EnsureSidecarAsync(absolute, ct).ConfigureAwait(false);

            await ExecuteWithRepairAsync(photo, absolute, args, ct).ConfigureAwait(false);

            var info = new FileInfo(absolute);
            long mtime = info.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond;
            string hash = ContentHash.Compute(absolute);

            lock (CatalogGate.Lock)
                _session.Db.Catalog.UpdatePhotoAfterMetadataWrite(photo.Id, info.Length, mtime, hash);
        }
        finally
        {
            MetadataWriteGate.Lock.Release();
        }
    }

    /// <summary>
    /// Ejecuta la escritura; si ExifTool la rechaza por un EXIF dañado, reconstruye ese bloque
    /// (el respaldo ya está hecho) y la repite una vez (tarea 133).
    /// </summary>
    private async Task ExecuteWithRepairAsync(Photo photo, string absolute, IReadOnlyList<string> args,
        CancellationToken ct)
    {
        try
        {
            await _exifTool.ExecuteAsync(args, ct).ConfigureAwait(false);
        }
        catch (ExifToolException ex) when (!PhotoMetadataArgs.IsSidecar(photo.FileName) && ExifRepair.IsRepairable(ex.Reason))
        {
            System.Diagnostics.Trace.TraceWarning(
                $"EXIF dañado en '{absolute}' ({ex.Reason}); se reconstruye y se repite la escritura.");
            await _exifTool.ExecuteAsync(ExifRepair.BuildArgs(absolute), ct).ConfigureAwait(false);
            await _exifTool.ExecuteAsync(args, ct).ConfigureAwait(false);
        }
    }

    private async Task EnsureSidecarAsync(string absolute, CancellationToken ct)
    {
        string sidecar = PhotoMetadataArgs.SidecarPath(absolute);
        if (File.Exists(sidecar))
            return;

        var args = new List<string>
        {
            "-overwrite_original",
            "-m",
            "-charset", "filename=utf8",
            "-tagsfromfile", absolute,
            "-o", sidecar,
        };
        await _exifTool.ExecuteAsync(args, ct).ConfigureAwait(false);
    }

    private sealed record DirtyPhoto(Photo Photo, long Rev, IReadOnlyList<(string Name, NormRect Rect)> Regions,
        IReadOnlyList<string> PlaceLevels);
}
