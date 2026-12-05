using Argos.App.Shell;
using Argos.Core.Dates;
using Argos.Core.Queries;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Lomos de año y mes dentro del flujo de la rejilla (docs/DISENO.md §14.3.2 y §15.7). Parte de
/// <see cref="PhotoGridViewModel"/>.
/// </summary>
public partial class PhotoGridViewModel
{
    /// <summary>Año mínimo sentinela para las fotos sin fecha en los recuentos por año.</summary>
    private const int UndatedKey = int.MinValue;

    /// <summary>Clave del catálogo que recuerda si la casilla «Meses» está activa (defecto: sí).</summary>
    private const string MonthSpinesKey = "browser.monthSpines";

    private Task _pendingMonthSpinesRefresh = Task.CompletedTask;

    /// <summary>
    /// Los lomos solo tienen sentido cuando el orden es por fecha: con «Nombre» y «Valoración» las
    /// fotos de distintos años se intercalan y el mismo año aparecería repetido (docs/DISENO.md
    /// §14.3.2, tarea 82). En «Parecido» tampoco hay lomos.
    /// </summary>
    private static bool ShowsSpines(PhotoSort sort) => sort is PhotoSort.DateAsc or PhotoSort.DateDesc;

    /// <summary>
    /// La casilla «Meses» activa o desactiva los lomos de mes; por defecto están activos y la
    /// preferencia se guarda en el catálogo como <c>browser.monthSpines</c> (§15.7).
    /// </summary>
    [ObservableProperty]
    private bool showMonthSpines = true;

    /// <summary>Espera a que termine la reconstrucción de lomos tras cambiar la casilla «Meses».</summary>
    internal Task WaitForMonthSpinesRefreshAsync() => _pendingMonthSpinesRefresh;

    /// <summary>
    /// Construye la secuencia que pinta la rejilla: por cada año, un lomo de año y, dentro de él, un
    /// lomo de mes cuando cambia el mes (si la casilla está activa). Las fotos sin fecha o con el mes
    /// desconocido (00) no llevan lomo de mes. Las fechas se leen en una sola tanda; nunca se consulta
    /// la base por celda.
    /// </summary>
    private async Task BuildSequenceAsync(int token)
    {
        List<PhotoCell> cells = _cells;
        long[] ids = cells.Select(cell => cell.PhotoId).ToArray();
        IReadOnlyDictionary<long, string?>? taken = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            _services.TryWithDatabase(session => session.Db.Catalog.GetTakenByIds(ids))).ConfigureAwait(true);

        if (taken is null)
        {
            if (token == Volatile.Read(ref _applyToken))
                _items = cells.Cast<GridItem>().ToList();
            return;
        }

        (int?[] years, int?[] months) = ResolveDates(cells, taken);
        Dictionary<int, int> yearCounts = CountYears(years);
        Dictionary<(int Year, int Month), int> monthCounts = CountMonths(years, months);

        var items = new List<GridItem>(cells.Count + 8);
        bool hasPrevious = false;
        int? previousYear = null;
        int? previousMonth = null;
        for (int index = 0; index < cells.Count; index++)
        {
            int? year = years[index];
            int? month = months[index];
            bool newYear = !hasPrevious || year != previousYear;
            if (newYear)
                items.Add(YearSpineCell.Create(year, yearCounts[year ?? UndatedKey], CellSize));

            if (newYear)
                previousMonth = null;

            if (year is int yearNumber && month is int monthNumber && monthNumber > 0)
            {
                if (ShowMonthSpines && month != previousMonth)
                    items.Add(MonthSpineCell.Create(yearNumber, monthNumber, monthCounts[(yearNumber, monthNumber)], CellSize));

                previousMonth = month;
            }

            items.Add(cells[index]);
            previousYear = year;
            hasPrevious = true;
        }

        if (token == Volatile.Read(ref _applyToken))
            _items = items;
    }

    /// <summary>Año y mes de la fecha efectiva de cada celda (null si no hay fecha o no se conoce).</summary>
    private static (int?[] Years, int?[] Months) ResolveDates(
        List<PhotoCell> cells, IReadOnlyDictionary<long, string?> taken)
    {
        var years = new int?[cells.Count];
        var months = new int?[cells.Count];
        for (int index = 0; index < cells.Count; index++)
        {
            PhotoCell cell = cells[index];
            taken.TryGetValue(cell.PhotoId, out string? takenText);
            if (EffectiveDate.Resolve(takenText, cell.FolderRelPath) is not { } date)
                continue;

            years[index] = date.Year;
            months[index] = date.Month;
        }

        return (years, months);
    }

    /// <summary>Fotos de la vista por año; las sin fecha se cuentan bajo <see cref="UndatedKey"/>.</summary>
    private static Dictionary<int, int> CountYears(int?[] years)
    {
        var counts = new Dictionary<int, int>();
        foreach (int? year in years)
        {
            int key = year ?? UndatedKey;
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        return counts;
    }

    /// <summary>Fotos de la vista por año y mes; los meses desconocidos (0) no se cuentan.</summary>
    private static Dictionary<(int Year, int Month), int> CountMonths(int?[] years, int?[] months)
    {
        var counts = new Dictionary<(int Year, int Month), int>();
        for (int index = 0; index < years.Length; index++)
        {
            if (years[index] is not int year || months[index] is not int month || month <= 0)
                continue;

            (int Year, int Month) key = (year, month);
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        return counts;
    }

    /// <summary>Reajusta las medidas de los lomos al cambiar el tamaño de miniatura (zoom, tarea 3).</summary>
    private void RefreshSpineMetrics()
    {
        foreach (GridItem item in _items)
        {
            if (item is YearSpineCell year)
                year.ApplyCellSize(CellSize);
            else if (item is MonthSpineCell month)
                month.ApplyCellSize(CellSize);
        }
    }

    /// <summary>Lee del catálogo si la casilla «Meses» estaba activa; ausente significa activa.</summary>
    private static bool LoadMonthSpines(AppServices services)
    {
        string? stored = services.TryWithDatabase(session => session.Db.Catalog.GetSetting(MonthSpinesKey));
        return !string.Equals(stored, "0", StringComparison.Ordinal);
    }

    /// <summary>Guarda la preferencia de la casilla «Meses»; en solo lectura no persiste.</summary>
    private void SaveMonthSpines(bool value)
    {
        try
        {
            _services.TryWithDatabase(session =>
                session.Db.Catalog.SetSetting(MonthSpinesKey, value ? "1" : "0"));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura se mantiene el valor de esta sesión.
        }
    }

    /// <summary>
    /// La casilla cambia al momento la secuencia de lomos sin volver a consultar las celdas: la
    /// selección se queda como está y el desplazamiento de la vista no se toca.
    /// </summary>
    partial void OnShowMonthSpinesChanged(bool value)
    {
        SaveMonthSpines(value);
        if (_cells.Count == 0)
            return;

        _pendingMonthSpinesRefresh = RefreshMonthSpinesAsync();
        BackgroundTask.Run(_pendingMonthSpinesRefresh, _services,
            "No puedo mostrar u ocultar los meses", "La rejilla no se ha podido actualizar");
    }

    private async Task RefreshMonthSpinesAsync()
    {
        int token = Volatile.Read(ref _applyToken);
        if (!ShowsSpines(_lastSort))
        {
            _items = _cells.Cast<GridItem>().ToList();
            OnPropertyChanged(nameof(Items));
            return;
        }

        await BuildSequenceAsync(token).ConfigureAwait(true);
        if (token == Volatile.Read(ref _applyToken))
            OnPropertyChanged(nameof(Items));
    }
}
