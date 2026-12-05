using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Marbete de carpeta en la rejilla (docs/DISENO.md §14.3.5): marca la primera foto de cada carpeta
/// y calcula las medidas del marbete según el paso del deslizador. Parte de
/// <see cref="PhotoGridViewModel"/>.
/// </summary>
public partial class PhotoGridViewModel
{
    /// <summary>Margen del marbete respecto al borde superior de la celda (§8.2.3, §14.3.5).</summary>
    private const double LabelTop = 6;

    /// <summary>Aire entre el marbete y el área de la imagen, 4 px (§14.3.5.3).</summary>
    private const double LabelGap = 4;

    /// <summary>
    /// Medidas del marbete por paso (docs/DISENO.md §14.3.3), en el mismo orden que
    /// <see cref="GridSizes.Steps"/>: alto, tamaño del glifo, y si lleva glifo, texto grande y contador.
    /// </summary>
    private static readonly LabelMetrics[] LabelTable =
    {
        new(20, 0, false, false, false),
        new(24, 0, false, false, false),
        new(24, 12, true, false, false),
        new(24, 12, true, false, true),
        new(28, 16, true, true, true),
        new(28, 16, true, true, true),
    };

    /// <summary>Alto del marbete (Hm de la tabla).</summary>
    [ObservableProperty]
    private double labelHeight;

    /// <summary>Tamaño del glifo de carpeta (0 si el paso no lo lleva).</summary>
    [ObservableProperty]
    private double labelGlyphSize;

    /// <summary>El paso muestra el glifo de carpeta (S ≥ 160).</summary>
    [ObservableProperty]
    private bool labelHasGlyph;

    /// <summary>El nombre del marbete usa `BodyStrong` y el glifo 16 (S ≥ 256).</summary>
    [ObservableProperty]
    private bool labelIsLarge;

    /// <summary>El paso muestra el contador de fotos de la carpeta (S ≥ 200).</summary>
    [ObservableProperty]
    private bool labelHasCounter;

    /// <summary>Alto de la franja del marbete: margen superior + Hm + aire (§14.3.5.3).</summary>
    public double LabelLaneHeight => LabelTop + LabelHeight + LabelGap;

    /// <summary>Contador del marbete con `Argos.Text.Counter` (S = 200).</summary>
    public bool LabelCounterIsSmall => LabelHasCounter && !LabelIsLarge;

    /// <summary>Contador del marbete con `Argos.Text.Caption` (S ≥ 256).</summary>
    public bool LabelCounterIsLarge => LabelHasCounter && LabelIsLarge;

    partial void OnLabelHeightChanged(double value) => OnPropertyChanged(nameof(LabelLaneHeight));

    partial void OnLabelHasCounterChanged(bool value) => NotifyLabelCounterChanged();

    partial void OnLabelIsLargeChanged(bool value) => NotifyLabelCounterChanged();

    private void NotifyLabelCounterChanged()
    {
        OnPropertyChanged(nameof(LabelCounterIsSmall));
        OnPropertyChanged(nameof(LabelCounterIsLarge));
    }

    /// <summary>Reajusta las medidas del marbete al tamaño de miniatura actual (zoom, tarea 3).</summary>
    private void RefreshLabelMetrics()
    {
        LabelMetrics metrics = LabelTable[GridSizes.StepIndex(CellSize)];
        LabelHeight = metrics.Height;
        LabelGlyphSize = metrics.GlyphSize;
        LabelHasGlyph = metrics.HasGlyph;
        LabelIsLarge = metrics.Large;
        LabelHasCounter = metrics.Counter;
    }

    /// <summary>
    /// El marbete de carpeta sale en todos los órdenes que recorren carpetas; solo «Parecido»
    /// (búsqueda por contenido) prescinde de él (docs/DISENO.md §14.3.2).
    /// </summary>
    private static bool ShowsFolderLabels(PhotoSort sort) => sort != PhotoSort.Relevance;

    /// <summary>
    /// Marca la primera celda de cada carpeta con el marbete (nombre, fecha, nota y número de fotos).
    /// En el orden del flujo (docs/DISENO.md §14.3.2), sin duplicar carpetas y con el recuento de la
    /// vista. La consulta se hace fuera del hilo de interfaz; si mientras tanto otro filtro se aplica,
    /// el marcado se descarta.
    /// </summary>
    private async Task BuildGroupsAsync(int token)
    {
        List<PhotoCell> cells = _cells;
        Dictionary<string, int> counts = CountPhotosPerFolder(cells);
        List<FolderMark> marks = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session =>
            {
                Catalog catalog = session.Db.Catalog;
                var loaded = new List<FolderMark>();
                string? currentPath = null;
                for (int index = 0; index < cells.Count; index++)
                {
                    if (_services.IsClosing)
                        return loaded;

                    string folderPath = cells[index].FolderRelPath;
                    if (index > 0 && string.Equals(folderPath, currentPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    currentPath = folderPath;
                    var node = new FolderNode(0, folderPath, LastSegment(folderPath), 0);
                    string title = node.DisplayName.Length > 0 ? node.DisplayName : "Toda la colección";
                    string? note = catalog.GetFolder(folderPath)?.Note;
                    string? subtitle = node.DateText;
                    if (!string.IsNullOrWhiteSpace(note))
                        subtitle = string.IsNullOrEmpty(subtitle) ? note : $"{subtitle} · {note}";
                    loaded.Add(new FolderMark(index, title, subtitle, counts[folderPath]));
                }

                return loaded;
            }) ?? new List<FolderMark>()
        ).ConfigureAwait(true);

        // Otro ApplyAsync ha reemplazado las celdas: este marcado ya no corresponde.
        if (token != Volatile.Read(ref _applyToken))
            return;

        foreach (FolderMark mark in marks)
        {
            if (mark.Index >= cells.Count)
                continue;
            PhotoCell cell = cells[mark.Index];
            cell.GroupTitle = mark.Title;
            cell.GroupSubtitle = mark.Subtitle;
            cell.FolderCount = mark.Count;
            cell.IsFolderStart = true;
        }
    }

    /// <summary>Fotos de la vista por carpeta, para el contador del marbete.</summary>
    private static Dictionary<string, int> CountPhotosPerFolder(List<PhotoCell> cells)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (PhotoCell cell in cells)
            counts[cell.FolderRelPath] = counts.TryGetValue(cell.FolderRelPath, out int count) ? count + 1 : 1;
        return counts;
    }

    private static string LastSegment(string relPath)
    {
        int slash = relPath.LastIndexOf('/');
        return slash < 0 ? relPath : relPath.Substring(slash + 1);
    }

    /// <summary>Fila marcada: índice de la primera foto de la carpeta y lo que muestra su marbete.</summary>
    private readonly record struct FolderMark(int Index, string Title, string? Subtitle, int Count);

    /// <summary>Medidas del marbete de un paso del deslizador (docs/DISENO.md §14.3.3).</summary>
    private readonly record struct LabelMetrics(double Height, double GlyphSize, bool HasGlyph, bool Large, bool Counter);
}
