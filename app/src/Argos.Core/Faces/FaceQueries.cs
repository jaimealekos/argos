using System.Text;
using Argos.Core.Collections;
using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Faces;

/// <summary>Fila de cara con los campos que usan sugerencias, agrupación y mesa.</summary>
internal sealed record FaceRow(long FaceId, long PhotoId, long? PersonId, FaceState State,
    long? SuggestedPersonId, double? SuggestedScore, long? ClusterId);

/// <summary>Lecturas de caras con el estado y el ámbito de carpeta pedidos.</summary>
internal static class FaceQueries
{
    private const string Columns =
        "f.id, f.photo_id, f.person_id, f.state, f.suggested_person_id, f.suggested_score, f.cluster_id";

    public static IReadOnlyList<FaceRow> Load(CollectionSession session, FaceState? state,
        string? folderRelPath, bool? hasPerson = null)
    {
        var sql = new StringBuilder($"SELECT {Columns} FROM faces f " +
            "JOIN photos p ON p.id = f.photo_id JOIN folders fo ON fo.id = p.folder_id WHERE 1 = 1");
        using var cmd = session.Db.Catalog.Connection.CreateCommand();

        if (state is FaceState value)
        {
            sql.Append(" AND f.state = $state");
            cmd.Parameters.AddWithValue("$state", (int)value);
        }
        if (hasPerson is bool person)
            sql.Append(person ? " AND f.person_id IS NOT NULL" : " AND f.person_id IS NULL");
        AddFolder(cmd, sql, folderRelPath);

        cmd.CommandText = sql.ToString();
        return Read(cmd);
    }

    public static IReadOnlyList<FaceRow> LoadByIds(CollectionSession session, IReadOnlyCollection<long> faceIds)
    {
        long[] ids = faceIds.Distinct().ToArray();
        if (ids.Length == 0)
            return Array.Empty<FaceRow>();

        var rows = new List<FaceRow>(ids.Length);
        foreach (long[] chunk in Chunks(ids))
        {
            using var cmd = session.Db.Catalog.Connection.CreateCommand();
            var names = new List<string>(chunk.Length);
            for (int index = 0; index < chunk.Length; index++)
            {
                string name = "$id" + index;
                names.Add(name);
                cmd.Parameters.AddWithValue(name, chunk[index]);
            }
            cmd.CommandText = $"SELECT {Columns} FROM faces f WHERE f.id IN ({string.Join(", ", names)});";
            rows.AddRange(Read(cmd));
        }
        return rows;
    }

    private static void AddFolder(SqliteCommand cmd, StringBuilder sql, string? folderRelPath)
    {
        if (string.IsNullOrWhiteSpace(folderRelPath))
            return;

        string folder = RelPath.Normalize(folderRelPath);
        if (folder.Length == 0)
            return;

        cmd.Parameters.AddWithValue("$folder", folder);
        cmd.Parameters.AddWithValue("$folderPrefix", EscapeLike(folder) + "/%");
        sql.Append(" AND (fo.rel_path = $folder OR fo.rel_path LIKE $folderPrefix ESCAPE '\\')");
    }

    private static IReadOnlyList<FaceRow> Read(SqliteCommand cmd)
    {
        var rows = new List<FaceRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FaceRow(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                (FaceState)reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6)));
        }
        return rows;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static IEnumerable<long[]> Chunks(long[] ids)
    {
        const int size = 500;
        for (int start = 0; start < ids.Length; start += size)
            yield return ids[start..Math.Min(start + size, ids.Length)];
    }
}
