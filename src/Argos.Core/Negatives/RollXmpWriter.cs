using System.IO;
using Argos.Core.Collections;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Negatives;

/// <summary>
/// Escribe cámara, película, forzado y código de carrete en el espacio <c>XMP-argos</c> de las
/// fotos de un carrete (propuesta 31), con respaldo previo y la misma exclusión que la cola de
/// metadatos. Devuelve un error por foto; una foto sin error se ha escrito y releído.
/// </summary>
public sealed class RollXmpWriter
{
    private readonly CollectionSession _session;
    private readonly IExifTool _exifTool;
    private readonly MetadataSync _sync;

    /// <summary>Crea el escritor sobre una colección abierta y su ExifTool (con <c>argos.config</c>).</summary>
    public RollXmpWriter(CollectionSession session, IExifTool exifTool)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _exifTool = exifTool ?? throw new ArgumentNullException(nameof(exifTool));
        _sync = new MetadataSync(session, exifTool, new MetadataBackup(session, exifTool));
    }

    /// <summary>Escribe y relee el XMP de cada foto; los fallos se devuelven como texto por foto.</summary>
    public async Task<IReadOnlyList<string>> WriteAsync(
        RollLink roll, IReadOnlyList<Photo> photos, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(roll);
        ArgumentNullException.ThrowIfNull(photos);

        var errors = new List<string>();
        foreach (Photo photo in photos)
        {
            ct.ThrowIfCancellationRequested();
            if (!PhotoMetadataArgs.IsWritable(photo.FileName))
            {
                errors.Add($"{photo.FileName}: formato sin escritura de metadatos");
                continue;
            }

            string absolute = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
            if (!File.Exists(absolute))
            {
                errors.Add($"{photo.FileName}: no encuentro el fichero");
                continue;
            }

            string? error = await _sync.WriteTagsAsync(photo, RollXmp.Build(photo, roll, absolute), ct)
                .ConfigureAwait(false);
            if (error is not null)
            {
                errors.Add($"{photo.FileName}: {error}");
                continue;
            }

            try
            {
                string target = PhotoMetadataArgs.IsSidecar(photo.FileName)
                    ? PhotoMetadataArgs.SidecarPath(absolute)
                    : absolute;
                string json = await _exifTool.ExecuteAsync(RollXmp.Read(target), ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(roll.Camera) &&
                    !json.Contains("\"Camera\"", StringComparison.Ordinal))
                {
                    errors.Add($"{photo.FileName}: ExifTool no ha releído la cámara del XMP.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add($"{photo.FileName}: {ex.Message}");
            }
        }

        return errors;
    }
}
