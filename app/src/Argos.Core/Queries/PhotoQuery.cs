using System.Globalization;
using Argos.Core.Dates;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Queries;

/// <summary>Orden del resultado de una consulta de fotos.</summary>
public enum PhotoSort
{
    FolderThenName,
    FolderThenNameDesc,
    DateAsc,
    DateDesc,
    RatingDesc,
    RatingAsc,
    Relevance,
}

/// <summary>Identificador, nombre de fichero y carpeta de una foto del resultado, sin cargar sus atributos.</summary>
public readonly record struct PhotoRef(long Id, string FileName, string FolderRelPath);

/// <summary>Responde al filtro combinado devolviendo identificadores de foto.</summary>
public sealed class PhotoQuery
{
    private readonly CatalogDb _db;

    /// <summary>Crea la consulta sobre la base de una colección.</summary>
    public PhotoQuery(CatalogDb db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    /// <summary>Identificadores de las fotos que cumplen el filtro, en el orden pedido.</summary>
    public IReadOnlyList<long> Run(PhotoFilter f, PhotoSort sort) =>
        RunRefs(f, sort).Select(reference => reference.Id).ToArray();

    /// <summary>
    /// Identificador y nombre de fichero de cada foto que cumple el filtro, en el orden pedido.
    /// Una sola consulta permite pintar la rejilla sin cargar el resto de atributos.
    /// </summary>
    public IReadOnlyList<PhotoRef> RunRefs(PhotoFilter f, PhotoSort sort)
    {
        if (f is null)
            throw new ArgumentNullException(nameof(f));

        List<CandidateRow> rows = ReadCandidates(f);
        IReadOnlyList<long> orderedIds = SortRows(rows, f, sort);
        var byId = new Dictionary<long, (string FileName, string FolderPath)>(rows.Count);
        foreach (CandidateRow row in rows)
            byId[row.Id] = (row.FileName, row.FolderPath);

        var references = new PhotoRef[orderedIds.Count];
        for (int index = 0; index < orderedIds.Count; index++)
        {
            (string fileName, string folderPath) = byId[orderedIds[index]];
            references[index] = new PhotoRef(orderedIds[index], fileName, folderPath);
        }

        return references;
    }

    private List<CandidateRow> ReadCandidates(PhotoFilter f)
    {
        var rows = new List<CandidateRow>();
        using var cmd = _db.Catalog.Connection.CreateCommand();
        string where = PhotoFilterSql.BuildWhere(_db, f, cmd);
        cmd.CommandText = "SELECT p.id, p.rel_path, p.rating, p.taken, fo.rel_path " +
            "FROM photos p JOIN folders fo ON fo.id = p.folder_id WHERE " + where + ";";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new CandidateRow(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
        }

        return rows;
    }

    /// <summary>Número de fotos que cumplen el filtro.</summary>
    public int Count(PhotoFilter f)
    {
        if (f is null)
            throw new ArgumentNullException(nameof(f));

        using var cmd = _db.Catalog.Connection.CreateCommand();
        string where = PhotoFilterSql.BuildWhere(_db, f, cmd);
        cmd.CommandText = "SELECT COUNT(*) FROM photos p JOIN folders fo ON fo.id = p.folder_id WHERE " + where + ";";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<long> SortRows(List<CandidateRow> rows, PhotoFilter f, PhotoSort sort)
    {
        switch (sort)
        {
            case PhotoSort.RatingDesc:
                rows.Sort(static (a, b) =>
                {
                    int byRating = b.Rating.CompareTo(a.Rating);
                    return byRating != 0 ? byRating : CompareByFolderThenName(a, b);
                });
                break;
            case PhotoSort.RatingAsc:
                rows.Sort(static (a, b) =>
                {
                    int byRating = a.Rating.CompareTo(b.Rating);
                    return byRating != 0 ? byRating : CompareByFolderThenName(a, b);
                });
                break;
            case PhotoSort.FolderThenNameDesc:
                rows.Sort(static (a, b) => CompareByFolderThenNameDesc(a, b));
                break;
            case PhotoSort.DateAsc:
                rows.Sort(static (a, b) => CompareByDate(a, b, descending: false));
                break;
            case PhotoSort.DateDesc:
                rows.Sort(static (a, b) => CompareByDate(a, b, descending: true));
                break;
            case PhotoSort.Relevance:
                if (f.RestrictToPhotoIds is { } restrict)
                {
                    var order = new Dictionary<long, int>();
                    for (int index = 0; index < restrict.Count; index++)
                        order.TryAdd(restrict[index], index);
                    rows.Sort((a, b) => OrderOf(order, a.Id).CompareTo(OrderOf(order, b.Id)));
                }
                else
                {
                    rows.Sort(CompareByFolderThenName);
                }
                break;
            default:
                rows.Sort(CompareByFolderThenName);
                break;
        }

        return rows.Select(r => r.Id).ToArray();
    }

    private static int OrderOf(Dictionary<long, int> order, long id) =>
        order.TryGetValue(id, out int index) ? index : int.MaxValue;

    /// <summary>Primero la carpeta y después el nombre de fichero, ambos en orden natural.</summary>
    private static int CompareByFolderThenName(CandidateRow a, CandidateRow b)
    {
        int byFolder = NaturalComparer.Instance.Compare(a.FolderPath, b.FolderPath);
        return byFolder != 0 ? byFolder : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
    }

    /// <summary>Mismo criterio que <see cref="CompareByFolderThenName"/> en sentido inverso.</summary>
    private static int CompareByFolderThenNameDesc(CandidateRow a, CandidateRow b)
    {
        int byFolder = NaturalComparer.Instance.Compare(b.FolderPath, a.FolderPath);
        return byFolder != 0 ? byFolder : NaturalComparer.Instance.Compare(b.FileName, a.FileName);
    }

    private static int CompareByDate(CandidateRow a, CandidateRow b, bool descending)
    {
        DateOnly? left = a.Date;
        DateOnly? right = b.Date;

        // Las fotos sin fecha van al final en ambos sentidos.
        if (left is null && right is null)
            return CompareByFolderThenName(a, b);
        if (left is null)
            return 1;
        if (right is null)
            return -1;

        int byDate = descending ? right.Value.CompareTo(left.Value) : left.Value.CompareTo(right.Value);
        return byDate != 0 ? byDate : CompareByFolderThenName(a, b);
    }

    /// <summary>Fila mínima para ordenar, con la fecha ya calculada una sola vez.</summary>
    private readonly struct CandidateRow
    {
        public CandidateRow(long id, string relPath, int rating, string? taken, string folderPath)
        {
            Id = id;
            RelPath = relPath;
            Rating = rating;
            Taken = taken;
            FolderPath = folderPath;
            Date = ComputeDate(taken, folderPath);
            int slash = relPath.LastIndexOf('/');
            FileName = slash < 0 ? relPath : relPath.Substring(slash + 1);
        }

        public long Id { get; }

        public string RelPath { get; }

        public int Rating { get; }

        public string? Taken { get; }

        public string FolderPath { get; }

        public string FileName { get; }

        public DateOnly? Date { get; }

        private static DateOnly? ComputeDate(string? taken, string folderPath)
        {
            if (EffectiveDate.Resolve(taken, folderPath) is not { } date)
                return null;

            return new DateOnly(date.Year, date.Month == 0 ? 1 : date.Month, date.Day == 0 ? 1 : date.Day);
        }
    }
}
