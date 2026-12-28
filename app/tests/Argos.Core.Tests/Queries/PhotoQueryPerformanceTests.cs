using System.Collections.Generic;
using System.Diagnostics;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.Core.Tests.Queries;

public class PhotoQueryPerformanceTests
{
    private const int PhotoCount = 20000;
    private const int FolderCount = 40;

    [Fact]
    public void CombinedFiltersWithPeopleAndPlaceOver20000PhotosRunUnder100Ms()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        (long principal, long secondary, long country, long cityA) = Seed(db);

        var query = new PhotoQuery(db);
        query.Run(new PhotoFilter(), PhotoSort.FolderThenName); // calienta el JIT

        var combinations = new (string Name, PhotoFilter Filter)[]
        {
            ("persona y lugar", new PhotoFilter
            {
                PersonIds = new[] { principal }, PeopleMode = PeopleMode.All, PlaceId = country, MinRating = 3,
            }),
            ("dos personas, ciudad y color", new PhotoFilter
            {
                PersonIds = new[] { principal, secondary }, PeopleMode = PeopleMode.Any, PlaceId = cityA,
                Colors = new[] { ColorLabel.Red, ColorLabel.Blue },
            }),
            ("lugar, años y texto", new PhotoFilter
            {
                PersonIds = new[] { principal }, PeopleMode = PeopleMode.All, PlaceId = country,
                YearFrom = 1990, YearTo = 2005, Text = "jose",
            }),
            ("dos personas en modo Y", new PhotoFilter
            {
                PersonIds = new[] { principal, secondary }, PeopleMode = PeopleMode.All, PlaceId = country,
            }),
        };

        foreach ((string name, PhotoFilter filter) in combinations)
        {
            var watch = Stopwatch.StartNew();
            IReadOnlyList<long> result = query.Run(filter, PhotoSort.DateAsc);
            watch.Stop();

            Assert.True(watch.ElapsedMilliseconds < 100, $"«{name}» tardó {watch.ElapsedMilliseconds} ms.");
            Assert.True(result.Count > 0, $"«{name}» no devolvió ninguna foto.");
        }
    }

    [Fact]
    public void DuplicatesFindOver20000PhotosRunsUnder2Seconds()
    {
        using var tmp = new TempDir();
        using var db = CatalogDb.Open(tmp.Root, JournalMode.Delete, readOnly: false);
        Seed(db);

        var watch = Stopwatch.StartNew();
        IReadOnlyList<DuplicateGroup> groups = Duplicates.Find(db);
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 2000, $"Duplicates.Find tardó {watch.ElapsedMilliseconds} ms.");
        _ = groups;
    }

    private static (long Principal, long Secondary, long Country, long CityA) Seed(CatalogDb db)
    {
        long country = db.Catalog.EnsurePlace(new[] { "País" });
        var cities = new long[10];
        for (int index = 0; index < cities.Length; index++)
            cities[index] = db.Catalog.EnsurePlace(new[] { "País", $"Ciudad {index}" });

        var folders = new long[FolderCount];
        for (int index = 0; index < FolderCount; index++)
        {
            folders[index] = db.Catalog.EnsureFolder($"2000.00.00/Evento{index}");
            db.Catalog.SetFolderPlace(folders[index], cities[index % cities.Length]);
        }

        long principal = db.Catalog.CreatePerson("Ana");
        long secondary = db.Catalog.CreatePerson("Luis");

        using var transaction = db.Catalog.Connection.BeginTransaction();
        InsertPhotos(db, folders, transaction);
        InsertFaces(db, principal, secondary, transaction);
        transaction.Commit();

        return (principal, secondary, country, cities[1]);
    }

    private static void InsertPhotos(CatalogDb db, long[] folders, SqliteTransaction transaction)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, " +
            "width, height, orientation, user_rotation, taken, rating, pick, color, note, phash, missing, added_utc) " +
            "VALUES($id, $folder, $name, $path, 100, 0, $hash, 10, 20, 1, 0, $taken, $rating, $pick, $color, $note, $phash, 0, 0);";
        SqliteParameter id = cmd.Parameters.Add("$id", SqliteType.Integer);
        SqliteParameter folder = cmd.Parameters.Add("$folder", SqliteType.Integer);
        SqliteParameter name = cmd.Parameters.Add("$name", SqliteType.Text);
        SqliteParameter path = cmd.Parameters.Add("$path", SqliteType.Text);
        SqliteParameter hash = cmd.Parameters.Add("$hash", SqliteType.Text);
        SqliteParameter taken = cmd.Parameters.Add("$taken", SqliteType.Text);
        SqliteParameter rating = cmd.Parameters.Add("$rating", SqliteType.Integer);
        SqliteParameter pick = cmd.Parameters.Add("$pick", SqliteType.Integer);
        SqliteParameter color = cmd.Parameters.Add("$color", SqliteType.Integer);
        SqliteParameter note = cmd.Parameters.Add("$note", SqliteType.Text);
        SqliteParameter phash = cmd.Parameters.Add("$phash", SqliteType.Integer);

        for (int index = 0; index < PhotoCount; index++)
        {
            int folderIndex = index % FolderCount;
            string fileName = $"f{index:D5}.jpg";
            id.Value = index + 1;
            folder.Value = folders[folderIndex];
            name.Value = fileName;
            path.Value = $"2000.00.00/Evento{folderIndex}/{fileName}";
            hash.Value = "hash-" + index;
            taken.Value = index % 3 == 0 ? $"{1990 + (index % 20):D4}-05-05T10:00:00" : DBNull.Value;
            rating.Value = index % 6;
            pick.Value = index % 4;
            color.Value = index % 10;
            note.Value = index % 100 == 0 ? "José en la playa" : index % 7 == 0 ? "otra nota" : DBNull.Value;
            phash.Value = unchecked((long)((ulong)index * 0x9E3779B97F4A7C15UL));
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertFaces(CatalogDb db, long principal, long secondary, SqliteTransaction transaction)
    {
        using var cmd = db.Catalog.Connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO faces(photo_id, x, y, w, h, person_id, state, source, created_utc) " +
            "VALUES($photo, 0.1, 0.1, 0.2, 0.2, $person, 1, 2, 0);";
        SqliteParameter photo = cmd.Parameters.Add("$photo", SqliteType.Integer);
        SqliteParameter person = cmd.Parameters.Add("$person", SqliteType.Integer);

        for (int index = 0; index < PhotoCount; index++)
        {
            photo.Value = index + 1;
            switch (index % 3)
            {
                case 0:
                    person.Value = principal;
                    cmd.ExecuteNonQuery();
                    break;
                case 1:
                    person.Value = secondary;
                    cmd.ExecuteNonQuery();
                    break;
                default:
                    person.Value = principal;
                    cmd.ExecuteNonQuery();
                    person.Value = secondary;
                    cmd.ExecuteNonQuery();
                    break;
            }
        }
    }
}
