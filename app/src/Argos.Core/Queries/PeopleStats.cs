using System.Globalization;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Queries;

/// <summary>Resumen de una persona para la ficha de personas.</summary>
public sealed record PersonSummary(long PersonId, string Name, int PhotoCount, int? FirstYear, int? LastYear, long? CoverFaceId)
{
    /// <summary>Encuadre guardado del retrato, o null si se recorta la cara como antes.</summary>
    public CoverCrop? CoverCrop { get; init; }
}

/// <summary>Persona que aparece junto a otra, con el número de fotos compartidas.</summary>
public sealed record CoPerson(long PersonId, string Name, int SharedPhotos);

/// <summary>Estadísticas de personas: recuentos, años, coocurrencia y caras sin nombre.</summary>
public sealed class PeopleStats
{
    private readonly CatalogDb _db;

    /// <summary>Crea las estadísticas sobre la base de una colección.</summary>
    public PeopleStats(CatalogDb db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    /// <summary>Todas las personas, por número de fotos descendente.</summary>
    public IReadOnlyList<PersonSummary> All()
    {
        bool hasCrop = _db.Catalog.HasPortraitCrop;
        var people = new List<(long Id, string Name, long? Cover, CoverCrop? Crop)>();
        using (var cmd = _db.Catalog.Connection.CreateCommand())
        {
            // Una base v2 abierta en solo lectura no tiene cover_x..cover_h: se lee la cara sola.
            cmd.CommandText = hasCrop
                ? "SELECT id, name, cover_face_id, cover_x, cover_y, cover_w, cover_h FROM people;"
                : "SELECT id, name, cover_face_id FROM people;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                people.Add((reader.GetInt64(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetInt64(2), hasCrop ? ReadCrop(reader, 3) : null));
            }
        }

        var stats = new Dictionary<long, (int Count, int? First, int? Last)>();
        using (var cmd = _db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT fa.person_id, COUNT(DISTINCT fa.photo_id), " +
                $"MIN({PhotoFilterSql.EffectiveYearSql}), MAX({PhotoFilterSql.EffectiveYearSql}) " +
                "FROM faces fa JOIN photos p ON p.id = fa.photo_id JOIN folders fo ON fo.id = p.folder_id " +
                "WHERE fa.state = 1 AND fa.person_id IS NOT NULL AND p.missing = 0 GROUP BY fa.person_id;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                stats[reader.GetInt64(0)] = (reader.GetInt32(1),
                    reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3));
            }
        }

        Dictionary<long, long> bestFace = BestFaces();
        var summaries = new List<PersonSummary>(people.Count);
        foreach ((long id, string name, long? cover, CoverCrop? crop) in people)
        {
            (int count, int? first, int? last) = stats.TryGetValue(id, out var found) ? found : (0, null, null);
            long? coverFace = cover ?? (bestFace.TryGetValue(id, out long faceId) ? faceId : null);
            summaries.Add(new PersonSummary(id, name, count, first, last, coverFace)
            {
                CoverCrop = cover is not null ? crop : null,
            });
        }

        summaries.Sort(static (a, b) =>
        {
            int byCount = b.PhotoCount.CompareTo(a.PhotoCount);
            return byCount != 0 ? byCount : NaturalComparer.Instance.Compare(a.Name, b.Name);
        });
        return summaries;
    }

    /// <summary>Años en que aparece una persona, ascendente.</summary>
    public IReadOnlyList<YearBucket> YearsOf(long personId)
    {
        using var cmd = _db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT y, COUNT(DISTINCT pid) FROM (SELECT " + PhotoFilterSql.EffectiveYearSql +
            " AS y, fa.photo_id AS pid FROM faces fa JOIN photos p ON p.id = fa.photo_id " +
            "JOIN folders fo ON fo.id = p.folder_id WHERE fa.state = 1 AND fa.person_id = $person " +
            "AND p.missing = 0) WHERE y IS NOT NULL GROUP BY y ORDER BY y ASC;";
        cmd.Parameters.AddWithValue("$person", personId);

        var buckets = new List<YearBucket>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            buckets.Add(new YearBucket(reader.GetInt32(0), reader.GetInt32(1)));
        return buckets;
    }

    /// <summary>Personas que aparecen junto a la indicada, por fotos compartidas descendente.</summary>
    public IReadOnlyList<CoPerson> AppearsWith(long personId, int top = 12)
    {
        var shared = new List<CoPerson>();
        using (var cmd = _db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT fa2.person_id, pe.name, COUNT(DISTINCT fa2.photo_id) " +
                "FROM faces fa1 JOIN faces fa2 ON fa2.photo_id = fa1.photo_id " +
                "JOIN photos p ON p.id = fa1.photo_id " +
                "JOIN people pe ON pe.id = fa2.person_id " +
                "WHERE fa1.person_id = $person AND fa1.state = 1 AND fa2.state = 1 " +
                "AND fa2.person_id IS NOT NULL AND fa2.person_id <> $person AND p.missing = 0 " +
                "GROUP BY fa2.person_id, pe.name;";
            cmd.Parameters.AddWithValue("$person", personId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                shared.Add(new CoPerson(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2)));
        }

        shared.Sort(static (a, b) =>
        {
            int byCount = b.SharedPhotos.CompareTo(a.SharedPhotos);
            return byCount != 0 ? byCount : NaturalComparer.Instance.Compare(a.Name, b.Name);
        });

        return top >= 0 && shared.Count > top ? shared.GetRange(0, top) : shared;
    }

    /// <summary>Número de caras sin confirmar y sin ignorar.</summary>
    public int UnnamedFaceCount()
    {
        using var cmd = _db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM faces WHERE state = 0;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static CoverCrop? ReadCrop(Microsoft.Data.Sqlite.SqliteDataReader reader, int start)
    {
        if (reader.IsDBNull(start) || reader.IsDBNull(start + 1) ||
            reader.IsDBNull(start + 2) || reader.IsDBNull(start + 3))
        {
            return null;
        }

        var crop = new CoverCrop(
            reader.GetDouble(start), reader.GetDouble(start + 1),
            reader.GetDouble(start + 2), reader.GetDouble(start + 3));
        return crop.IsValid ? crop : null;
    }

    private Dictionary<long, long> BestFaces()
    {
        var best = new Dictionary<long, long>();
        using var cmd = _db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT fa.person_id, fa.id FROM faces fa " +
            "WHERE fa.state = 1 AND fa.person_id IS NOT NULL " +
            "ORDER BY fa.person_id, COALESCE(fa.det_score, -1) DESC, (fa.w * fa.h) DESC, fa.id ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long personId = reader.GetInt64(0);
            if (!best.ContainsKey(personId))
                best[personId] = reader.GetInt64(1);
        }
        return best;
    }
}
