using Argos.App.Browser;
using Argos.App.Faces;
using Argos.App.Memory;
using Argos.App.People;
using Argos.App.Timeline;
using Argos.Core.Queries;

namespace Argos.App.Shell;

/// <summary>
/// Conecta los avisos de cada módulo <c>app-*</c> con el <see cref="NavigationService"/>: qué
/// pantalla o ventana hay que abrir y con qué filtro. Las vistas llaman aquí al construir sus
/// ViewModels; así ningún módulo conoce a los demás.
/// </summary>
public static class NavigationWiring
{
    /// <summary>Cablea el navegador: abrir el visor y el panel de análisis de una carpeta.</summary>
    public static void Attach(BrowserViewModel browser, NavigationService nav)
    {
        browser.ViewerRequested += (_, _) => OpenViewerFromGrid(browser.Grid, nav);
        browser.AnalyzeRequested += (_, node) => nav.ToFaces(new FacesNavigation
        {
            OpenAnalysis = true,
            AnalysisScope = node?.RelPath,
        });
    }

    /// <summary>Cablea la lista de personas: fotos con su chip y revisión de sus caras.</summary>
    public static void Attach(PeopleViewModel people, NavigationService nav)
    {
        people.ShowPhotosRequested += (_, personId) =>
            nav.ToBrowser(new BrowserNavigation { Filter = PersonFilter(personId) });
        people.ReviewFacesRequested += (_, personId) => nav.ToFaces(new FacesNavigation
        {
            PersonId = personId == 0 ? null : personId,
        });
    }

    /// <summary>Cablea la ficha de persona: revisar caras y abrir el visor con la secuencia de la rejilla.</summary>
    public static void Attach(PersonDetailViewModel detail, NavigationService nav)
    {
        detail.ReviewFacesRequested += (_, personId) =>
            nav.ToFaces(new FacesNavigation { PersonId = personId });
        detail.ViewerRequested += (_, _) => OpenViewerFromGrid(detail.Grid, nav);
    }

    /// <summary>Cablea la línea temporal: abre en el visor las fotos del periodo elegido.</summary>
    public static void Attach(TimelineViewModel timeline, NavigationService nav) =>
        timeline.ViewerRequested += (_, _) => OpenViewerFromGrid(timeline.Grid, nav);

    /// <summary>Cablea el mapa: abre en el visor las fotos de la rejilla o del grupo elegido.</summary>
    public static void Attach(Argos.App.Map.MapViewModel map, NavigationService nav) =>
        map.ViewerRequested += (_, _) => OpenViewerFromGrid(map.Grid, nav);

    /// <summary>Cablea la mesa de caras: abrir la foto con la cara resaltada.</summary>
    public static void Attach(FaceBoardViewModel board, NavigationService nav) =>
        board.OpenPhotoRequested += (_, item) =>
            nav.OpenViewer(new ViewerNavigation(new[] { item.PhotoId }, 0, item.FaceId));

    /// <summary>Cablea el diálogo de duplicados: ir a la carpeta de la foto en la rejilla.</summary>
    public static void Attach(DuplicatesViewModel duplicates, NavigationService nav) =>
        duplicates.ShowInFolderRequested += (_, photo) => nav.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPath = FolderOf(photo.RelPath), IncludeSubfolders = false },
            SelectPhotoId = photo.PhotoId,
        });

    private static PhotoFilter PersonFilter(long personId) => new()
    {
        PersonIds = new[] { personId },
        IncludeSubfolders = true,
    };

    private static string? FolderOf(string relPath)
    {
        int slash = relPath.LastIndexOf('/');
        return slash <= 0 ? null : relPath.Substring(0, slash);
    }

    private static void OpenViewerFromGrid(PhotoGridViewModel grid, NavigationService nav)
    {
        (IReadOnlyList<long> ids, int index) = grid.ViewerSequence(grid.Current?.PhotoId ?? 0);
        if (ids.Count == 0)
            return;

        nav.OpenViewer(new ViewerNavigation(ids, index, null));
    }
}
