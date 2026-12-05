using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Storage;
using Argos.Core.Tests.Imaging;
using Xunit;

namespace Argos.Core.Tests.Metadata;

/// <summary>Colección temporal con sesión abierta y JPG sintéticos para las pruebas de metadatos.</summary>
internal sealed class MetadataTemp : IDisposable
{
    private MetadataTemp(string root, CollectionSession session)
    {
        Root = root;
        Session = session;
    }

    public string Root { get; }

    public CollectionSession Session { get; }

    public static MetadataTemp Create()
    {
        string root = Path.Combine(Path.GetTempPath(), "argos-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new MetadataTemp(root, CollectionSession.Open(root));
    }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public long AddPhoto(string rel, int width = 100, int height = 80, int orientation = 1, string? taken = null)
    {
        string full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Synthetic.WriteJpeg(full, width, height, orientation, taken);

        var info = new FileInfo(full);
        long mtime = info.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond;
        long folderId = Session.Db.Catalog.EnsureFolder(RelPath.Parent(rel));
        return Session.Db.Catalog.InsertPhoto(new NewPhoto(folderId, Path.GetFileName(rel), rel, info.Length, mtime,
            ContentHash.Compute(full), width, height, orientation, taken));
    }

    public long DirtyCount()
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM metadata_dirty;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public (int GpsState, double? Lat, double? Lon) Gps(long photoId)
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT gps_state, lat, lon FROM photos WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0),
            reader.IsDBNull(1) ? null : reader.GetDouble(1),
            reader.IsDBNull(2) ? null : reader.GetDouble(2));
    }

    public (int Attempts, string? LastError) Dirty(long photoId)
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT attempts, last_error FROM metadata_dirty WHERE photo_id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return (-1, null);
        return (reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    public long DirtyRev(long photoId)
    {
        using var cmd = Session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT rev FROM metadata_dirty WHERE photo_id = $id;";
        cmd.Parameters.AddWithValue("$id", photoId);
        object? value = cmd.ExecuteScalar();
        return value is null ? -1 : Convert.ToInt64(value);
    }

    public void Dispose()
    {
        try
        {
            Session.Dispose();
        }
        catch (Exception)
        {
            // Cerrar la sesión no debe hacer fallar la prueba.
        }

        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
    }
}

/// <summary>ExifTool falso que devuelve lo que diga la prueba y guarda las órdenes recibidas.</summary>
internal sealed class FakeExifTool : IExifTool
{
    public List<IReadOnlyList<string>> Calls { get; } = new();

    public Func<IReadOnlyList<string>, string>? Handler { get; set; }

    public Task<string> ExecuteAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        Calls.Add(args.ToArray());
        return Task.FromResult(Handler is null ? string.Empty : Handler(args));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>ExifTool real instalado en el equipo, o null.</summary>
internal static class ExifToolTest
{
    public static string? Path => ExifToolLocator.Find(null);

    public static string Require()
    {
        string? path = Path;
        if (path is null)
            Assert.Skip("No hay ExifTool instalado; se salta la prueba real.");
        return path!;
    }
}
