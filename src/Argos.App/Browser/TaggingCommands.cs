using Argos.App.Shell;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.App.Browser;

/// <summary>
/// Etiquetado digiKam sobre una selección de fotos. Lo usan la rejilla, el visor y el panel
/// de información; tras aplicar el cambio avisa por <see cref="AppServices.PhotosChanged"/>.
/// </summary>
public static class TaggingCommands
{
    /// <summary>Fija las estrellas (0..5); si todas ya tienen esa nota, la quita (pone 0).</summary>
    public static void SetRating(AppServices services, IReadOnlyCollection<long> ids, int rating)
    {
        if (services?.Session is null || ids is null || ids.Count == 0)
            return;

        int effective = rating;
        bool applied = false;
        services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            if (rating > 0)
            {
                bool allMatch = true;
                foreach (long id in ids)
                {
                    if (services.IsClosing)
                        return;
                    if (catalog.GetPhoto(id)?.Rating != rating)
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                    effective = 0;
            }

            catalog.SetRating(ids, effective);
            applied = true;
        });

        if (!applied)
            return;
        services.RaisePhotosChanged(ids.ToArray());
    }

    /// <summary>Fija la decisión del usuario sobre las fotos indicadas.</summary>
    public static void SetPick(AppServices services, IReadOnlyCollection<long> ids, Pick pick)
    {
        if (services?.Session is null || ids is null || ids.Count == 0)
            return;

        if (!services.TryWithDatabase(session => session.Db.Catalog.SetPick(ids, pick)))
            return;
        services.RaisePhotosChanged(ids.ToArray());
    }

    /// <summary>Fija la etiqueta de color de las fotos indicadas.</summary>
    public static void SetColor(AppServices services, IReadOnlyCollection<long> ids, ColorLabel color)
    {
        if (services?.Session is null || ids is null || ids.Count == 0)
            return;

        if (!services.TryWithDatabase(session => session.Db.Catalog.SetColor(ids, color)))
            return;
        services.RaisePhotosChanged(ids.ToArray());
    }
}
