using System;
using System.IO;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Imaging;

namespace Argos.Core.Tests.Export;

/// <summary>Colección temporal con sesión abierta y JPG sintéticos para las pruebas de exportación.</summary>
internal sealed class ExportTemp : IDisposable
{
    private ExportTemp(string root, CollectionSession session)
    {
        Root = root;
        Session = session;
    }

    public string Root { get; }

    public CollectionSession Session { get; }

    public static ExportTemp Create()
    {
        string root = Path.Combine(Path.GetTempPath(), "argos-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new ExportTemp(root, CollectionSession.Open(root));
    }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Escribe un JPEG sintético y lo registra en el catálogo con sus dimensiones ya orientadas.</summary>
    public long AddPhoto(string rel, int width, int height, int orientation = 1, string? taken = null)
    {
        string full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Synthetic.WriteJpeg(full, width, height, orientation, taken);

        long folderId = Session.Db.Catalog.EnsureFolder(RelPath.Parent(rel));
        string fileName = Path.GetFileName(rel);
        return Session.Db.Catalog.InsertPhoto(new NewPhoto(folderId, fileName, rel, new FileInfo(full).Length, 0,
            "hash-" + rel, width, height, orientation, taken));
    }

    /// <summary>Inserta una cara confirmada de la persona indicada.</summary>
    public long AddConfirmedFace(long photoId, long personId, NormRect rect) =>
        AddFace(photoId, personId, rect, FaceState.Confirmed);

    /// <summary>Inserta una cara con el estado indicado.</summary>
    public long AddFace(long photoId, long personId, NormRect rect, FaceState state) =>
        Session.Db.Catalog.InsertFace(new NewFace(photoId, rect, personId, state, FaceSource.Detector, 0.9));

    public void Dispose()
    {
        try
        {
            Session.Dispose();
        }
        catch (Exception)
        {
            // Cerrar la sesión no debe hacer fallar la prueba.
        }

        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
    }
}
