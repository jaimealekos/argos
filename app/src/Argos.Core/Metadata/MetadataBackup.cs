using System.Globalization;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;

namespace Argos.Core.Metadata;

/// <summary>
/// Copia los metadatos de una foto, no los píxeles, antes de la primera escritura, y deja
/// constancia en un manifiesto. Si ya hay respaldo, no hace nada.
/// </summary>
public sealed class MetadataBackup
{
    private const string BackupFolder = "respaldo-metadatos";
    private const string ManifestName = "manifiesto.csv";
    private const string ManifestHeader = "fecha_utc;rel_path;tamano;content_hash";

    private readonly CollectionSession _session;
    private readonly IExifTool _exifTool;
    private readonly object _manifestLock = new();

    /// <summary>Crea el servicio de respaldo sobre una colección abierta.</summary>
    public MetadataBackup(CollectionSession session, IExifTool exifTool)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _exifTool = exifTool ?? throw new ArgumentNullException(nameof(exifTool));
    }

    /// <summary>
    /// Antes de la primera escritura de un fichero, copia todos sus metadatos a
    /// `_argos\respaldo-metadatos\<rel_path>.exv` y añade su línea al manifiesto.
    /// </summary>
    public async Task EnsureBackupAsync(Photo photo, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(photo);

        string directory = Path.Combine(_session.ArgosDir, BackupFolder);
        string target = Path.Combine(directory, photo.RelPath.Replace('/', Path.DirectorySeparatorChar) + ".exv");
        if (File.Exists(target))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string absolute = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
        string sidecar = PhotoMetadataArgs.SidecarPath(absolute);

        if (PhotoMetadataArgs.IsSidecar(photo.FileName) && File.Exists(sidecar))
        {
            // Un sidecar que ya existía se respalda tal cual.
            File.Copy(sidecar, target, overwrite: false);
        }
        else
        {
            var args = new List<string>
            {
                "-overwrite_original",
                "-m",
                "-charset", "filename=utf8",
                "-tagsfromfile", absolute,
                "-all:all",
                "-o", target,
            };
            await _exifTool.ExecuteAsync(args, ct).ConfigureAwait(false);
        }

        AppendManifest(photo, target);
    }

    private void AppendManifest(Photo photo, string target)
    {
        string manifest = Path.Combine(_session.ArgosDir, BackupFolder, ManifestName);
        lock (_manifestLock)
        {
            bool exists = File.Exists(manifest);
            using var writer = new StreamWriter(manifest, append: true);
            if (!exists)
                writer.WriteLine(ManifestHeader);

            string date = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            long size = new FileInfo(target).Length;
            writer.WriteLine(string.Join(";", date, photo.RelPath, size.ToString(CultureInfo.InvariantCulture),
                photo.ContentHash));
        }
    }
}
