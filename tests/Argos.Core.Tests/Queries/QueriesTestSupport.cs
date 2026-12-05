using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Tests.Queries;

/// <summary>Atajos para montar catálogos temporales en las pruebas de consultas.</summary>
internal static class Queries
{
    /// <summary>Inserta una foto en la carpeta de su ruta y aplica sus etiquetas.</summary>
    public static long AddPhoto(CatalogDb db, string relPath, string? taken = null, int rating = 0,
        Pick pick = Pick.None, ColorLabel color = ColorLabel.None, string? note = null, long? placeId = null)
    {
        long folderId = db.Catalog.EnsureFolder(RelPath.Parent(relPath));
        long id = db.Catalog.InsertPhoto(new NewPhoto(folderId, RelPath.FileName(relPath), relPath, 100, 0,
            "hash-" + relPath, 10, 20, 1, taken));
        if (rating != 0)
            db.Catalog.SetRating(new[] { id }, rating);
        if (pick != Pick.None)
            db.Catalog.SetPick(new[] { id }, pick);
        if (color != ColorLabel.None)
            db.Catalog.SetColor(new[] { id }, color);
        if (note is not null)
            db.Catalog.SetPhotoNote(id, note);
        if (placeId is long place)
            db.Catalog.SetPhotoPlace(new[] { id }, place);
        return id;
    }

    /// <summary>Inserta una cara cuadrada con el estado indicado.</summary>
    public static long AddFace(CatalogDb db, long photoId, long? personId, FaceState state, double? score = null)
        => db.Catalog.InsertFace(new NewFace(photoId, new NormRect(0.1, 0.1, 0.2, 0.2), personId, state,
            FaceSource.Manual, score));
}
