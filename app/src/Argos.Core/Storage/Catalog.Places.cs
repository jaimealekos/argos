using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    /// <summary>Todos los lugares ordenados por nombre natural.</summary>
    public IReadOnlyList<Place> GetPlaces()
    {
        var places = new List<Place>();
        using (var cmd = CreateCommand($"SELECT {PlaceColumns} FROM places;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                places.Add(ReadPlace(reader));
        }
        places.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
        return places;
    }

    /// <summary>Crea la jerarquía de lugares indicada y devuelve el id del último.</summary>
    public long EnsurePlace(IReadOnlyList<string> pathFromRoot)
    {
        EnsureWritable();
        if (pathFromRoot is null || pathFromRoot.Count == 0)
            throw new ArgumentException("La ruta del lugar no puede estar vacía.", nameof(pathFromRoot));

        using var scope = BeginWrite();
        long? parentId = null;
        long placeId = 0;
        foreach (string name in pathFromRoot)
        {
            placeId = FindPlace(parentId, name, scope.Transaction) ?? InsertPlace(parentId, name, scope.Transaction);
            parentId = placeId;
        }
        scope.Commit();
        return placeId;
    }

    /// <summary>Ruta legible de un lugar: «España › Madrid › Casa».</summary>
    public string PlacePath(long placeId)
    {
        var names = new List<string>();
        long? current = placeId;
        while (current is long id)
        {
            using var cmd = CreateCommand("SELECT parent_id, name FROM places WHERE id = $id;");
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                break;
            long? parent = reader.IsDBNull(0) ? null : reader.GetInt64(0);
            names.Add(reader.GetString(1));
            current = parent;
        }

        if (names.Count == 0)
            throw new InvalidOperationException($"No existe el lugar {placeId}.");
        names.Reverse();
        return string.Join(" › ", names);
    }

    private long? FindPlace(long? parentId, string name, SqliteTransaction? transaction)
    {
        using var cmd = CreateCommand(parentId is null
            ? "SELECT id FROM places WHERE parent_id IS NULL AND name = $name;"
            : "SELECT id FROM places WHERE parent_id = $parent AND name = $name;", transaction);
        if (parentId is long parent)
            cmd.Parameters.AddWithValue("$parent", parent);
        cmd.Parameters.AddWithValue("$name", name);
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    private long InsertPlace(long? parentId, string name, SqliteTransaction? transaction)
    {
        using var cmd = CreateCommand(
            "INSERT INTO places(parent_id, name) VALUES($parent, $name);", transaction);
        cmd.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.ExecuteNonQuery();
        return _connection.LastInsertId(transaction);
    }
}
