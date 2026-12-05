using System.Globalization;
using Argos.Core.Model;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Queries;

/// <summary>Traduce un filtro a condiciones SQL parametrizadas y utilidades de apoyo.</summary>
internal static class PhotoFilterSql
{
    /// <summary>Número máximo de valores ligados directamente en un `IN`.</summary>
    private const int MaxInParameters = 500;

    /// <summary>Año efectivo de una foto: el de `taken` o, si falta, el de su carpeta.</summary>
    internal const string EffectiveYearSql = "COALESCE(taken_year(p.taken), folder_year(fo.rel_path))";

    /// <summary>Condiciones SQL del filtro (sin la palabra WHERE), añadiendo sus parámetros al comando.</summary>
    public static string BuildWhere(CatalogDb db, PhotoFilter f, SqliteCommand cmd) =>
        BuildWhere(db.Catalog, f, cmd);

    /// <summary>Condiciones SQL del filtro usando el catálogo ya abierto.</summary>
    internal static string BuildWhere(Catalog catalog, PhotoFilter f, SqliteCommand cmd)
    {
        var conditions = new List<string>();

        if (!f.IncludeMissing)
            conditions.Add("p.missing = 0");

        AddFolder(f, cmd, conditions);
        AddRollFolders(f, cmd, conditions);
        AddPeople(f, cmd, conditions);

        if (f.MinRating is int minRating)
        {
            cmd.Parameters.AddWithValue("$minRating", minRating);
            conditions.Add("p.rating >= $minRating");
        }

        if (f.Picks.Count > 0)
            conditions.Add(InClause(cmd, "p.pick", f.Picks.Select(static p => (long)(int)p), "$pick"));
        if (f.Colors.Count > 0)
            conditions.Add(InClause(cmd, "p.color", f.Colors.Select(static c => (long)(int)c), "$color"));

        if (f.YearFrom is int yearFrom)
        {
            cmd.Parameters.AddWithValue("$yearFrom", yearFrom);
            conditions.Add($"{EffectiveYearSql} >= $yearFrom");
        }
        if (f.YearTo is int yearTo)
        {
            cmd.Parameters.AddWithValue("$yearTo", yearTo);
            conditions.Add($"{EffectiveYearSql} <= $yearTo");
        }

        if (f.Undated)
            conditions.Add($"{EffectiveYearSql} IS NULL");

        AddPlace(catalog, f, cmd, conditions);

        if (f.HasUnnamedFaces is bool unnamed)
        {
            const string unnamedFaces = "EXISTS (SELECT 1 FROM faces unn WHERE unn.photo_id = p.id AND unn.state = 0)";
            conditions.Add(unnamed ? unnamedFaces : "NOT " + unnamedFaces);
        }

        if (f.HasNote is bool hasNote)
        {
            const string note = "(p.note IS NOT NULL AND p.note <> '')";
            conditions.Add(hasNote ? note : "NOT " + note);
        }

        if (f.HasAudio is bool hasAudio)
        {
            const string audio = "EXISTS (SELECT 1 FROM recordings rec WHERE rec.photo_id = p.id)";
            conditions.Add(hasAudio ? audio : "NOT " + audio);
        }

        if (!string.IsNullOrWhiteSpace(f.Text))
        {
            cmd.Parameters.AddWithValue("$text", "%" + EscapeLike(SqliteFunctions.NormalizeText(f.Text!)) + "%");
            conditions.Add("unaccent_lower(COALESCE(p.file_name, '') || char(10) || " +
                "COALESCE(p.note, '') || char(10) || COALESCE(fo.note, '')) LIKE $text ESCAPE '\\'");
        }

        if (f.RestrictToPhotoIds is { } restrict)
            conditions.Add(restrict.Count == 0 ? "0 = 1" : InClause(cmd, "p.id", restrict, "$restrict"));

        return conditions.Count == 0 ? "1 = 1" : string.Join(" AND ", conditions);
    }

    private static void AddFolder(PhotoFilter f, SqliteCommand cmd, List<string> conditions)
    {
        string[] folders = FolderPaths(f);
        if (folders.Length == 0)
            return;

        conditions.Add(OrFolderClause(cmd, folders, f.IncludeSubfolders, "$folder"));
    }

    /// <summary>Carpetas de carretes: OR entre ellas y, siempre, sus subcarpetas.</summary>
    private static void AddRollFolders(PhotoFilter f, SqliteCommand cmd, List<string> conditions)
    {
        string[] folders = NormalizePaths(f.RollFolders);
        if (folders.Length == 0)
            return;

        conditions.Add(OrFolderClause(cmd, folders, includeSubfolders: true, "$roll"));
    }

    /// <summary>Condición «la foto está en alguna de estas carpetas», con sus parámetros ligados.</summary>
    private static string OrFolderClause(SqliteCommand cmd, string[] folders, bool includeSubfolders, string prefix)
    {
        var clauses = new List<string>(folders.Length);
        for (int index = 0; index < folders.Length; index++)
        {
            string name = prefix + index.ToString(CultureInfo.InvariantCulture);
            cmd.Parameters.AddWithValue(name, folders[index]);
            if (includeSubfolders)
            {
                string prefixName = name + "Prefix";
                cmd.Parameters.AddWithValue(prefixName, EscapeLike(folders[index]) + "/%");
                clauses.Add($"(fo.rel_path = {name} OR fo.rel_path LIKE {prefixName} ESCAPE '\\')");
            }
            else
            {
                clauses.Add($"fo.rel_path = {name}");
            }
        }

        // Varias carpetas: una foto de cualquiera de ellas. El OR no duplica filas aunque una
        // carpeta seleccionada contenga a otra.
        return clauses.Count == 1 ? clauses[0] : "(" + string.Join(" OR ", clauses) + ")";
    }

    /// <summary>Carpetas efectivas del filtro, normalizadas y sin repetir (varias o la única).</summary>
    private static string[] FolderPaths(PhotoFilter f)
    {
        IEnumerable<string> paths = f.FolderRelPaths.Count > 0
            ? f.FolderRelPaths
            : string.IsNullOrEmpty(f.FolderRelPath) ? [] : [f.FolderRelPath];

        return NormalizePaths(paths);
    }

    /// <summary>Normaliza rutas relativas y quita vacías y repetidas (sin distinguir mayúsculas).</summary>
    private static string[] NormalizePaths(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        foreach (string path in paths)
        {
            string folder = RelPath.Normalize(path);
            if (folder.Length > 0 && seen.Add(folder))
                folders.Add(folder);
        }

        return folders.ToArray();
    }

    private static void AddPeople(PhotoFilter f, SqliteCommand cmd, List<string> conditions)
    {
        if (f.PersonIds.Count == 0)
            return;

        long[] ids = f.PersonIds.Distinct().ToArray();
        string people = InClause(cmd, "person_id", ids, "$person");
        if (f.PeopleMode == PeopleMode.All)
        {
            cmd.Parameters.AddWithValue("$personCount", ids.Length);
            conditions.Add($"p.id IN (SELECT photo_id FROM faces WHERE state = 1 AND {people} " +
                "GROUP BY photo_id HAVING COUNT(DISTINCT person_id) = $personCount)");
        }
        else
        {
            conditions.Add($"p.id IN (SELECT photo_id FROM faces WHERE state = 1 AND {people})");
        }
    }

    private static void AddPlace(Catalog catalog, PhotoFilter f, SqliteCommand cmd, List<string> conditions)
    {
        if (f.PlaceId is not long placeId)
            return;

        HashSet<long> places = DescendantPlaces(catalog, placeId);
        if (places.Count == 0)
        {
            conditions.Add("0 = 1");
            return;
        }

        string placeClause = InClause(cmd, "p.place_id", places, "$place");
        long[] folderIds = FolderEffectivePlaces(catalog)
            .Where(kv => kv.Value is long folderPlace && places.Contains(folderPlace))
            .Select(static kv => kv.Key)
            .ToArray();

        if (folderIds.Length == 0)
        {
            conditions.Add(placeClause);
        }
        else
        {
            string folderClause = InClause(cmd, "p.folder_id", folderIds, "$folderPlace");
            conditions.Add($"({placeClause} OR (p.place_id IS NULL AND {folderClause}))");
        }
    }

    /// <summary>
    /// Condición `IN` parametrizada; a partir de <see cref="MaxInParameters"/> valores pasa el
    /// conjunto como JSON y lo recorre con `json_each` para no agotar los parámetros de SQLite.
    /// </summary>
    private static string InClause(SqliteCommand cmd, string column, IEnumerable<long> values, string prefix)
    {
        long[] array = values.Distinct().ToArray();
        if (array.Length == 0)
            return "0 = 1";

        if (array.Length <= MaxInParameters)
            return $"{column} IN ({BindLongs(cmd, array, prefix)})";

        string json = "[" + string.Join(",", array.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]";
        string name = prefix + "Json";
        cmd.Parameters.AddWithValue(name, json);
        return $"{column} IN (SELECT value FROM json_each({name}))";
    }

    private static HashSet<long> DescendantPlaces(Catalog catalog, long rootId)
    {
        var children = new Dictionary<long, List<long>>();
        bool found = false;
        using (var cmd = catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, parent_id FROM places;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                if (id == rootId)
                    found = true;
                if (!reader.IsDBNull(1))
                {
                    long parent = reader.GetInt64(1);
                    if (!children.TryGetValue(parent, out List<long>? list))
                    {
                        list = [];
                        children[parent] = list;
                    }
                    list.Add(id);
                }
            }
        }

        var result = new HashSet<long>();
        if (!found)
            return result;

        var pending = new Stack<long>();
        pending.Push(rootId);
        while (pending.Count > 0)
        {
            long id = pending.Pop();
            if (!result.Add(id))
                continue;
            if (children.TryGetValue(id, out List<long>? kids))
            {
                foreach (long kid in kids)
                    pending.Push(kid);
            }
        }
        return result;
    }

    private static Dictionary<long, long?> FolderEffectivePlaces(Catalog catalog)
    {
        var parent = new Dictionary<long, long?>();
        var own = new Dictionary<long, long?>();
        foreach (Folder folder in catalog.GetFolders())
        {
            parent[folder.Id] = folder.ParentId;
            own[folder.Id] = folder.PlaceId;
        }

        var effective = new Dictionary<long, long?>(parent.Count);
        foreach (long id in parent.Keys)
            Resolve(id);
        return effective;

        long? Resolve(long id)
        {
            if (effective.TryGetValue(id, out long? cached))
                return cached;
            if (own[id] is long place)
            {
                effective[id] = place;
                return place;
            }
            long? inherited = parent[id] is long parentId ? Resolve(parentId) : null;
            effective[id] = inherited;
            return inherited;
        }
    }

    private static string BindLongs(SqliteCommand cmd, IReadOnlyList<long> values, string prefix)
    {
        var names = new List<string>(values.Count);
        for (int index = 0; index < values.Count; index++)
        {
            string name = prefix + index.ToString(CultureInfo.InvariantCulture);
            names.Add(name);
            cmd.Parameters.AddWithValue(name, values[index]);
        }
        return string.Join(", ", names);
    }

    /// <summary>Escapa los comodines de LIKE usando '\' como carácter de escape.</summary>
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
