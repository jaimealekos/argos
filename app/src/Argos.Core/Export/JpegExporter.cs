using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;

namespace Argos.Core.Export;

/// <summary>
/// Exporta JPG reducidos a una carpeta destino, con orientación aplicada, sin EXIF de
/// orientación, sin sobrescribir y, si se pide, con su sidecar XMP al lado.
/// </summary>
public sealed class JpegExporter
{
    private readonly CollectionSession _session;
    private XmpWriter? _xmp;

    /// <summary>Crea el exportador sobre una colección abierta.</summary>
    public JpegExporter(CollectionSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Exporta las fotos indicadas; una foto ilegible suma en `Failed` y no detiene el lote.</summary>
    public async Task<ExportResult> ExportAsync(IReadOnlyList<long> photoIds, JpegExportOptions o,
        IProgress<ExportProgress>? p, CancellationToken ct)
    {
        if (o is null)
            throw new ArgumentNullException(nameof(o));
        if (o.Quality is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(o.Quality), o.Quality, "La calidad JPEG debe estar entre 1 y 100.");

        photoIds ??= Array.Empty<long>();
        ExportSupport.EnsureAllowedDestination(_session, o.TargetDir);
        Directory.CreateDirectory(o.TargetDir);

        return await Task.Run(() =>
        {
            var catalog = _session.Db.Catalog;
            int written = 0;
            int failed = 0;
            var errors = new List<string>();

            for (int index = 0; index < photoIds.Count; index++)
            {
                ExportSupport.ThrowIfCancelled(ct);
                long id = photoIds[index];
                try
                {
                    Photo photo = catalog.GetPhoto(id)
                        ?? throw new InvalidOperationException($"No existe la foto {id}.");
                    ExportOne(photo, o);
                    written++;
                    ExportSupport.Report(p, index + 1, photoIds.Count, photo.FileName);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    errors.Add($"{id}: {ex.Message}");
                    ExportSupport.Report(p, index + 1, photoIds.Count, null);
                }
            }

            return new ExportResult(written, failed, errors, Path.GetFullPath(o.TargetDir));
        }, ct);
    }

    private void ExportOne(Photo photo, JpegExportOptions o)
    {
        string source = ExportSupport.AbsolutePath(_session, photo.RelPath);
        BitmapSource bitmap = ImageLoader.Load(source, o.MaxLongSide ?? 0, photo.UserRotation);
        byte[] jpeg = ExportSupport.EncodeJpeg(bitmap, o.Quality);

        string fileName = ExportSupport.Sanitize(BuildName(photo, o.Names));
        string target = ExportSupport.UniquePath(o.TargetDir, fileName);
        File.WriteAllBytes(target, jpeg);

        if (o.WriteXmp)
        {
            _xmp ??= new XmpWriter(_session);
            File.WriteAllText(target + ".xmp", _xmp.BuildXmp(photo.Id), ExportSupport.Utf8NoBom);
        }
    }

    private static string BuildName(Photo photo, NamePattern pattern)
    {
        string name = EnsureJpegExtension(photo.FileName);
        string folder = RelPath.Parent(photo.RelPath);
        string folderName = folder.Length == 0 ? string.Empty : RelPath.FileName(folder);

        return pattern switch
        {
            NamePattern.Original => name,
            NamePattern.FolderAndName => folderName.Length == 0 ? name : folderName + "_" + name,
            NamePattern.DateAndName => DatePrefix(photo.Taken) is string date ? date + "_" + name : name,
            _ => throw new ArgumentOutOfRangeException(nameof(pattern), pattern, "Patrón de nombre desconocido."),
        };
    }

    /// <summary>Fuerza la extensión `.jpg` salvo que ya sea `.jpg` o `.jpeg`.</summary>
    private static string EnsureJpegExtension(string fileName)
    {
        string extension = Path.GetExtension(fileName);
        if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
            return fileName;

        return Path.ChangeExtension(fileName, ".jpg");
    }

    private static string? DatePrefix(string? taken)
    {
        if (string.IsNullOrWhiteSpace(taken))
            return null;
        return DateTime.TryParse(taken, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }
}
