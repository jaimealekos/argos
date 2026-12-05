using System.Globalization;
using Argos.Core.Storage;

namespace Argos.Core.Queries;

/// <summary>Un año con su número de fotos.</summary>
public sealed record YearBucket(int Year, int Count);

/// <summary>Una foto con su mes efectivo; <c>Month</c> es 0 cuando solo se conoce el año.</summary>
public sealed record PhotoMonth(long PhotoId, int Year, int Month);

/// <summary>Línea temporal: fotos agrupadas por año, con o sin filtro.</summary>
public sealed class Timeline
{
    private readonly CatalogDb _db;

    /// <summary>Crea la línea temporal sobre la base de una colección.</summary>
    public Timeline(CatalogDb db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    /// <summary>Años con al menos una foto, ascendente; año de la foto o de su carpeta.</summary>
    public IReadOnlyList<YearBucket> Years(PhotoFilter? within = null)
    {
        PhotoFilter filter = within ?? new PhotoFilter();
        using var cmd = _db.Catalog.Connection.CreateCommand();
        string where = PhotoFilterSql.BuildWhere(_db, filter, cmd);
        cmd.CommandText = "SELECT y, COUNT(*) FROM (SELECT " + PhotoFilterSql.EffectiveYearSql + " AS y " +
            "FROM photos p JOIN folders fo ON fo.id = p.folder_id WHERE " + where + ") " +
            "WHERE y IS NOT NULL GROUP BY y ORDER BY y ASC;";

        var buckets = new List<YearBucket>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            buckets.Add(new YearBucket(reader.GetInt32(0), reader.GetInt32(1)));
        return buckets;
    }

    /// <summary>
    /// Fotos ordenadas por su mes efectivo (EXIF y, si falta, fecha de la carpeta), para agrupar la
    /// rejilla de la línea temporal por mes. Las fotos sin fecha van al final con (0, 0)
    /// (docs/DISENO.md §8.5).
    /// </summary>
    public IReadOnlyList<PhotoMonth> PhotosByMonth(PhotoFilter? within = null, bool ascending = true)
    {
        PhotoFilter filter = within ?? new PhotoFilter();
        using var cmd = _db.Catalog.Connection.CreateCommand();
        string where = PhotoFilterSql.BuildWhere(_db, filter, cmd);
        string order = ascending ? "ASC" : "DESC";
        cmd.CommandText = "SELECT p.id, effective_month(p.taken, fo.rel_path) AS m " +
            "FROM photos p JOIN folders fo ON fo.id = p.folder_id WHERE " + where +
            " ORDER BY m IS NULL, m " + order + ", p.rel_path " + order + ";";

        var photos = new List<PhotoMonth>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            if (reader.IsDBNull(1))
            {
                photos.Add(new PhotoMonth(id, 0, 0));
                continue;
            }

            int key = reader.GetInt32(1);
            photos.Add(new PhotoMonth(id, key / 100, key % 100));
        }
        return photos;
    }

    /// <summary>Número de fotos sin fecha de foto ni fecha de carpeta.</summary>
    public int Undated(PhotoFilter? within = null)
    {
        PhotoFilter filter = within ?? new PhotoFilter();
        using var cmd = _db.Catalog.Connection.CreateCommand();
        string where = PhotoFilterSql.BuildWhere(_db, filter, cmd);
        cmd.CommandText = "SELECT COUNT(*) FROM photos p JOIN folders fo ON fo.id = p.folder_id WHERE " + where +
            " AND " + PhotoFilterSql.EffectiveYearSql + " IS NULL;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
