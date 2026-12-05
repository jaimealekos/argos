using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    /// <summary>Todas las carpetas ordenadas por ruta natural.</summary>
    public IReadOnlyList<Folder> GetFolders()
    {
        var folders = new List<Folder>();
        using (var cmd = CreateCommand($"SELECT {FolderColumns} FROM folders;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                folders.Add(ReadFolder(reader));
        }
        folders.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.RelPath, b.RelPath));
        return folders;
    }

    /// <summary>Carpeta por ruta relativa, o null.</summary>
    public Folder? GetFolder(string relPath)
    {
        using var cmd = CreateCommand($"SELECT {FolderColumns} FROM folders WHERE rel_path = $p;");
        cmd.Parameters.AddWithValue("$p", relPath);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadFolder(reader) : null;
    }

    /// <summary>Crea la carpeta y sus padres si faltan y devuelve su id; "" es la raíz.</summary>
    public long EnsureFolder(string relPath)
    {
        EnsureWritable();
        string normalized = RelPath.Normalize(relPath);

        using var scope = BeginWrite();
        long folderId = EnsureFolderCore(normalized, scope.Transaction);
        scope.Commit();
        return folderId;
    }

    /// <summary>
    /// Cambia la ruta, el nombre y el padre de una carpeta sin tocarla de identidad: conserva su
    /// nota, su lugar y su portada. No es deshacible.
    /// </summary>
    public void UpdateFolderPath(long folderId, string relPath, long? parentId, string name)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand(
            "UPDATE folders SET rel_path = $path, parent_id = $parent, name = $name WHERE id = $id;",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$path", RelPath.Normalize(relPath));
        cmd.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$id", folderId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>
    /// Pasa a <paramref name="targetId"/> la nota, el lugar y la portada de
    /// <paramref name="sourceId"/> que al destino le falten. No borra ninguna fila.
    /// </summary>
    public void CopyFolderDetails(long sourceId, long targetId)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using var cmd = CreateCommand("""
            UPDATE folders SET
                note = COALESCE(note, (SELECT note FROM folders WHERE id = $source)),
                place_id = COALESCE(place_id, (SELECT place_id FROM folders WHERE id = $source)),
                cover_photo_id = COALESCE(cover_photo_id, (SELECT cover_photo_id FROM folders WHERE id = $source))
            WHERE id = $target;
            """, scope.Transaction);
        cmd.Parameters.AddWithValue("$source", sourceId);
        cmd.Parameters.AddWithValue("$target", targetId);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    /// <summary>Borra una carpeta vacía (sin fotos ni subcarpetas). No es deshacible.</summary>
    public void DeleteFolderIfEmpty(long folderId)
    {
        if (!TryDeleteFolderIfEmpty(folderId))
            throw new InvalidOperationException("La carpeta no está vacía; no se puede borrar.");
    }

    /// <summary>
    /// Borra la carpeta si no tiene fotos ni subcarpetas y dice si lo hizo. No es deshacible.
    /// </summary>
    public bool TryDeleteFolderIfEmpty(long folderId)
    {
        EnsureWritable();
        using var scope = BeginWrite();
        using (var count = CreateCommand(
            "SELECT (SELECT COUNT(*) FROM photos WHERE folder_id = $id) + " +
            "(SELECT COUNT(*) FROM folders WHERE parent_id = $id);", scope.Transaction))
        {
            count.Parameters.AddWithValue("$id", folderId);
            if (Convert.ToInt64(count.ExecuteScalar()) != 0)
                return false;
        }

        using (var delete = CreateCommand("DELETE FROM folders WHERE id = $id;", scope.Transaction))
        {
            delete.Parameters.AddWithValue("$id", folderId);
            delete.ExecuteNonQuery();
        }
        scope.Commit();
        return true;
    }

    /// <summary>Número de fotos no ausentes por carpeta, contando solo las directas.</summary>
    public IReadOnlyDictionary<long, int> CountPhotosPerFolder()
    {
        var counts = new Dictionary<long, int>();
        using var cmd = CreateCommand(
            "SELECT folder_id, COUNT(*) FROM photos WHERE missing = 0 GROUP BY folder_id;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            counts[reader.GetInt64(0)] = reader.GetInt32(1);
        return counts;
    }

    /// <summary>
    /// Número de fotos no ausentes por carpeta de primer nivel, contando sus subcarpetas. La clave
    /// es el nombre de la carpeta de primer nivel; las fotos que cuelgan de la raíz van bajo "".
    /// </summary>
    public IReadOnlyDictionary<string, int> CountPhotosByTopLevelFolder()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using var cmd = CreateCommand(
            "SELECT CASE WHEN instr(rel_path, '/') > 0 " +
            "THEN substr(rel_path, 1, instr(rel_path, '/') - 1) ELSE '' END, COUNT(*) " +
            "FROM photos WHERE missing = 0 GROUP BY 1;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            counts[reader.GetString(0)] = reader.GetInt32(1);
        return counts;
    }

    /// <summary>
    /// Ids de las primeras fotos no ausentes de cada carpeta de primer nivel, en orden natural de
    /// nombre de fichero. Solo trae id y nombre; no carga objetos <see cref="Photo"/>.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> GetFirstPhotoIdsByTopLevelFolder(int take)
    {
        if (take < 1)
            throw new ArgumentOutOfRangeException(nameof(take), "Hay que pedir al menos una foto.");

        var groups = new Dictionary<string, List<(long Id, string Name)>>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = CreateCommand(
            "SELECT CASE WHEN instr(rel_path, '/') > 0 " +
            "THEN substr(rel_path, 1, instr(rel_path, '/') - 1) ELSE '' END, id, file_name " +
            "FROM photos WHERE missing = 0;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                string top = reader.GetString(0);
                if (!groups.TryGetValue(top, out List<(long, string)>? list))
                {
                    list = [];
                    groups[top] = list;
                }
                list.Add((reader.GetInt64(1), reader.GetString(2)));
            }
        }

        var result = new Dictionary<string, IReadOnlyList<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, List<(long Id, string Name)>> pair in groups)
        {
            pair.Value.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
            result[pair.Key] = pair.Value.Take(take).Select(static item => item.Id).ToArray();
        }
        return result;
    }

    /// <summary>Número de fotos por carpeta incluidas las ausentes, contando solo las directas.</summary>
    public IReadOnlyDictionary<long, int> CountAllPhotosPerFolder()
    {
        var counts = new Dictionary<long, int>();
        using var cmd = CreateCommand("SELECT folder_id, COUNT(*) FROM photos GROUP BY folder_id;");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            counts[reader.GetInt64(0)] = reader.GetInt32(1);
        return counts;
    }

    private long EnsureFolderCore(string relPath, SqliteTransaction transaction)
    {
        if (relPath.Length == 0)
            return EnsureFolderRow(string.Empty, null, string.Empty, transaction);

        long? parentId = null;
        long folderId = 0;
        string prefix = string.Empty;
        foreach (string part in relPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            prefix = prefix.Length == 0 ? part : prefix + "/" + part;
            folderId = EnsureFolderRow(prefix, parentId, part, transaction);
            parentId = folderId;
        }
        return folderId;
    }

    private long EnsureFolderRow(string relPath, long? parentId, string name, SqliteTransaction transaction)
    {
        using (var find = CreateCommand("SELECT id FROM folders WHERE rel_path = $p;", transaction))
        {
            find.Parameters.AddWithValue("$p", relPath);
            if (find.ExecuteScalar() is long existing)
                return existing;
        }

        using (var insert = CreateCommand(
            "INSERT INTO folders(rel_path, parent_id, name) VALUES($path, $parent, $name);", transaction))
        {
            insert.Parameters.AddWithValue("$path", relPath);
            insert.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$name", name);
            insert.ExecuteNonQuery();
        }
        return _connection.LastInsertId(transaction);
    }

    private long? FirstNaturalPhotoId(string sql, long folderId)
    {
        long? best = null;
        string? bestPath = null;
        using var cmd = CreateCommand(sql);
        cmd.Parameters.AddWithValue("$id", folderId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            string path = reader.GetString(1);
            if (bestPath is null || NaturalComparer.Instance.Compare(path, bestPath) < 0)
            {
                best = id;
                bestPath = path;
            }
        }
        return best;
    }
}
