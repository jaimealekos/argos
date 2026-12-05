using Argos.Core.Collections;
using Argos.Core.Model;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

public sealed partial class Catalog
{
    /// <summary>Lista de personas ordenada por nombre natural.</summary>
    public IReadOnlyList<Person> GetPeople()
    {
        var people = new List<Person>();
        using (var cmd = CreateCommand($"SELECT {PersonColumns} FROM people;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                people.Add(ReadPerson(reader));
        }
        people.Sort(static (a, b) => NaturalComparer.Instance.Compare(a.Name, b.Name));
        return people;
    }

    /// <summary>Persona por id, o null.</summary>
    public Person? GetPerson(long id)
    {
        using var cmd = CreateCommand($"SELECT {PersonColumns} FROM people WHERE id = $id;");
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPerson(reader) : null;
    }

    /// <summary>Persona por nombre sin distinguir mayúsculas, o null.</summary>
    public Person? FindPersonByName(string name)
    {
        using var cmd = CreateCommand($"SELECT {PersonColumns} FROM people WHERE name = $name;");
        cmd.Parameters.AddWithValue("$name", name);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadPerson(reader) : null;
    }

    /// <summary>Crea una persona. Deshacible.</summary>
    public long CreatePerson(string name)
    {
        EnsureWritable();
        if (FindPersonByName(name) is not null)
            throw new DuplicateNameException(name);

        long id;
        Person created;
        using (var scope = BeginWrite())
        {
            created = new Person(0, name, null, null, null, null, null);
            InsertPersonRow(created, scope.Transaction);
            id = _connection.LastInsertId(scope.Transaction);
            scope.Commit();
            created = created with { Id = id };
        }

        _undo.Push($"Crear persona «{name}»",
            () => DeletePersonRow(id),
            () => InsertPersonRowWithId(created));
        return id;
    }

    /// <summary>Actualiza los datos de una persona. Deshacible.</summary>
    public void UpdatePerson(Person p)
    {
        EnsureWritable();
        Person? previous = GetPerson(p.Id) ?? throw new InvalidOperationException($"No existe la persona {p.Id}.");
        Person? clash = FindPersonByName(p.Name);
        if (clash is not null && clash.Id != p.Id)
            throw new DuplicateNameException(p.Name);

        UpdatePersonRow(p);
        _undo.Push($"Editar persona «{p.Name}»",
            () => UpdatePersonRow(previous),
            () => UpdatePersonRow(p));
    }

    /// <summary>Renombra una persona; lanza si el nombre ya existe. Deshacible.</summary>
    public void RenamePerson(long id, string newName)
    {
        EnsureWritable();
        Person? current = GetPerson(id) ?? throw new InvalidOperationException($"No existe la persona {id}.");
        Person? clash = FindPersonByName(newName);
        if (clash is not null && clash.Id != id)
            throw new DuplicateNameException(newName);

        string oldName = current.Name;
        UpdatePersonName(id, newName);
        _undo.Push($"Renombrar persona «{oldName}»",
            () => UpdatePersonName(id, oldName),
            () => UpdatePersonName(id, newName));
    }

    /// <summary>Funde dos personas: mueve las caras a la destino y borra la origen. Deshacible.</summary>
    public void MergePeople(long sourceId, long targetId)
    {
        EnsureWritable();
        if (sourceId == targetId)
            throw new ArgumentException("No se puede fundir una persona consigo misma.");
        Person source = GetPerson(sourceId) ?? throw new InvalidOperationException($"No existe la persona {sourceId}.");
        Person target = GetPerson(targetId) ?? throw new InvalidOperationException($"No existe la persona {targetId}.");

        var faces = ReadFacesOfPerson(sourceId);
        CoverCrop? sourceCrop = GetPersonCoverCrop(sourceId);

        using (var scope = BeginWrite())
        {
            using (var move = CreateCommand("UPDATE faces SET person_id = $target WHERE person_id = $source;", scope.Transaction))
            {
                move.Parameters.AddWithValue("$target", targetId);
                move.Parameters.AddWithValue("$source", sourceId);
                move.ExecuteNonQuery();
            }
            using (var delete = CreateCommand("DELETE FROM people WHERE id = $id;", scope.Transaction))
            {
                delete.Parameters.AddWithValue("$id", sourceId);
                delete.ExecuteNonQuery();
            }
            scope.Commit();
        }

        _undo.Push($"Fundir «{source.Name}» en «{target.Name}»",
            () =>
            {
                using var scope = BeginWrite();
                InsertPersonRowWithId(source, sourceCrop, scope.Transaction);
                foreach ((long faceId, long? personId, FaceState state) in faces)
                    SetFacePersonAndState(faceId, personId, state, scope.Transaction);
                scope.Commit();
            },
            () =>
            {
                using var scope = BeginWrite();
                foreach ((long faceId, _, FaceState state) in faces)
                    SetFacePersonAndState(faceId, targetId, state, scope.Transaction);
                using var delete = CreateCommand("DELETE FROM people WHERE id = $id;", scope.Transaction);
                delete.Parameters.AddWithValue("$id", sourceId);
                delete.ExecuteNonQuery();
                scope.Commit();
            });
    }

    /// <summary>Borra una persona; sus caras quedan sin confirmar y sin persona. Deshacible.</summary>
    public void DeletePerson(long id)
    {
        EnsureWritable();
        Person? person = GetPerson(id) ?? throw new InvalidOperationException($"No existe la persona {id}.");
        var snapshot = ReadFacesOfPerson(id);
        CoverCrop? coverCrop = GetPersonCoverCrop(id);

        using (var scope = BeginWrite())
        {
            foreach ((long faceId, _, _) in snapshot)
                SetFacePersonAndState(faceId, null, FaceState.Unconfirmed, scope.Transaction);
            using (var delete = CreateCommand("DELETE FROM people WHERE id = $id;", scope.Transaction))
            {
                delete.Parameters.AddWithValue("$id", id);
                delete.ExecuteNonQuery();
            }
            scope.Commit();
        }

        _undo.Push($"Borrar persona «{person.Name}»",
            () =>
            {
                using var scope = BeginWrite();
                InsertPersonRowWithId(person, coverCrop, scope.Transaction);
                foreach ((long faceId, long? personId, FaceState state) in snapshot)
                    SetFacePersonAndState(faceId, personId, state, scope.Transaction);
                scope.Commit();
            },
            () =>
            {
                using var scope = BeginWrite();
                foreach ((long faceId, _, _) in snapshot)
                    SetFacePersonAndState(faceId, null, FaceState.Unconfirmed, scope.Transaction);
                using var delete = CreateCommand("DELETE FROM people WHERE id = $id;", scope.Transaction);
                delete.Parameters.AddWithValue("$id", id);
                delete.ExecuteNonQuery();
                scope.Commit();
            });
    }

    // ---------------------------------------------------------------- Apoyo de personas

    private void InsertPersonRow(Person p, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand(
            "INSERT INTO people(name, birth_year, death_year, relation, note, cover_face_id) " +
            "VALUES($name, $birth, $death, $relation, $note, $cover);", scope.Transaction);
        BindPersonFields(cmd, p);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void InsertPersonRowWithId(Person p, CoverCrop? crop = null,
        SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand(
            "INSERT INTO people(id, name, birth_year, death_year, relation, note, cover_face_id, " +
            "cover_x, cover_y, cover_w, cover_h) " +
            "VALUES($id, $name, $birth, $death, $relation, $note, $cover, $x, $y, $w, $h);",
            scope.Transaction);
        cmd.Parameters.AddWithValue("$id", p.Id);
        BindPersonFields(cmd, p);
        cmd.Parameters.AddWithValue("$x", crop is { } c ? c.X : DBNull.Value);
        cmd.Parameters.AddWithValue("$y", crop is { } c2 ? c2.Y : DBNull.Value);
        cmd.Parameters.AddWithValue("$w", crop is { } c3 ? c3.Width : DBNull.Value);
        cmd.Parameters.AddWithValue("$h", crop is { } c4 ? c4.Height : DBNull.Value);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void UpdatePersonRow(Person p, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        // No toca cover_x..cover_h: editar los datos no cambia el encuadre y el deshacer lo conserva.
        using var cmd = CreateCommand(
            "UPDATE people SET name = $name, birth_year = $birth, death_year = $death, relation = $relation, " +
            "note = $note, cover_face_id = $cover WHERE id = $id;", scope.Transaction);
        BindPerson(cmd, p);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void DeletePersonRow(long id, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("DELETE FROM people WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private void UpdatePersonName(long id, string name, SqliteTransaction? transaction = null)
    {
        using var scope = BeginWrite(transaction);
        using var cmd = CreateCommand("UPDATE people SET name = $name WHERE id = $id;", scope.Transaction);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        scope.Commit();
    }

    private static void BindPerson(SqliteCommand cmd, Person p)
    {
        cmd.Parameters.AddWithValue("$id", p.Id);
        BindPersonFields(cmd, p);
    }

    private static void BindPersonFields(SqliteCommand cmd, Person p)
    {
        cmd.Parameters.AddWithValue("$name", p.Name);
        cmd.Parameters.AddWithValue("$birth", (object?)p.BirthYear ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$death", (object?)p.DeathYear ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$relation", (object?)p.Relation ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$note", (object?)p.Note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cover", (object?)p.CoverFaceId ?? DBNull.Value);
    }

    private List<(long FaceId, long? PersonId, FaceState State)> ReadFacesOfPerson(long personId)
    {
        var faces = new List<(long, long?, FaceState)>();
        using var cmd = CreateCommand("SELECT id, person_id, state FROM faces WHERE person_id = $person;");
        cmd.Parameters.AddWithValue("$person", personId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            faces.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), (FaceState)reader.GetInt32(2)));
        return faces;
    }
}
