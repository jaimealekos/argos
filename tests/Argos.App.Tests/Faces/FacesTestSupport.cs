using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Argos.App.Tests.Faces;

/// <summary>Utilidades compartidas por las pruebas de la mesa de caras y el panel de análisis.</summary>
internal static class FacesTestSupport
{
    private const string EngineRelativePath = "src/Argos.Engine/bin/Release/net10.0-windows/win-x64/argos-engine.exe";

    /// <summary>Abre una colección temporal y devuelve el estado compartido y los diálogos falsos.</summary>
    public static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenAsync(TempCollection tmp)
    {
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        DisableAutoFaces(services);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    /// <summary>Abre una colección temporal con el motor real en modo <c>--fake</c>.</summary>
    public static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenWithFakeEngineAsync(TempCollection tmp)
    {
        string executable = RequireEngine();
        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs,
            _ => new EngineClient(new EngineOptions(executable, Path.GetTempPath(), Fake: true)));
        DisableAutoFaces(services);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    /// <summary>Abre una colección con un motor que no existe, para probar el fallo del análisis.</summary>
    public static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenWithMissingEngineAsync(TempCollection tmp)
    {
        var dialogs = new FakeDialogService();
        string missing = Path.Combine(Path.GetTempPath(), "argos-engine-falta-" + Guid.NewGuid().ToString("N") + ".exe");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs,
            _ => new EngineClient(new EngineOptions(missing, Path.GetTempPath(), Fake: true)));
        DisableAutoFaces(services);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    /// <summary>
    /// Abre una colección temporal en solo lectura: la escanea primero en escritura y luego
    /// coloca un bloqueo ajeno reciente que fuerza el modo lectura.
    /// </summary>
    public static async Task<(AppServices Services, FakeDialogService Dialogs)> OpenReadOnlyAsync(TempCollection tmp)
    {
        var writable = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        DisableAutoFaces(writable);
        await writable.OpenCollectionAsync(tmp.Root);
        writable.CloseCollection();

        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));

        var dialogs = new FakeDialogService();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        return (services, dialogs);
    }

    /// <summary>Las pruebas de este módulo prueban el análisis manual, no el automático.</summary>
    private static void DisableAutoFaces(AppServices services) =>
        services.UpdateSettings(s => s with { AutoDetectFaces = false });

    /// <summary>Salta la prueba si el ejecutable del motor no está compilado.</summary>
    public static string RequireEngine()
    {
        string? executable = FindEngineExecutable();
        if (executable is null)
            Assert.Skip("No hay argos-engine.exe compilado; se salta la prueba de integración.");
        return executable!;
    }

    /// <summary>Escribe un JPEG con textura (tablero) para que las caras detectadas sean nítidas.</summary>
    public static void WriteTexturedJpeg(TempCollection tmp, string relative, int width = 400, int height = 300)
    {
        const int cell = 8;
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte value = ((x / cell + y / cell) % 2 == 0) ? (byte)0 : (byte)255;
                int offset = (y * width + x) * 4;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);

        string full = tmp.PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, stream.ToArray());
    }

    /// <summary>Identificador de la foto por su ruta relativa.</summary>
    public static long PhotoId(AppServices services, string relPath)
    {
        Photo? photo;
        lock (CatalogGate.Lock)
            photo = services.Session!.Db.Catalog.GetPhotoByPath(relPath);
        Assert.NotNull(photo);
        return photo!.Id;
    }

    /// <summary>Inserta una cara sin confirmar, con sugerencia y/o grupo si se indican.</summary>
    public static long AddFace(AppServices services, long photoId, long? suggestedPerson = null,
        double? score = null, long? clusterId = null)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        long faceId = catalog.InsertFace(new NewFace(photoId, new NormRect(0.1, 0.1, 0.2, 0.2),
            null, FaceState.Unconfirmed, FaceSource.Detector, 0.9));
        if (suggestedPerson is not null || score is not null)
            catalog.SetSuggestions(new[] { new FaceSuggestion(faceId, suggestedPerson, score) });
        if (clusterId is not null)
            catalog.SetClusters(new Dictionary<long, long?> { [faceId] = clusterId });
        return faceId;
    }

    /// <summary>Inserta muchas caras sueltas en una sola transacción y devuelve sus identificadores.</summary>
    public static long[] SeedLooseFaces(AppServices services, int count)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        long folderId = catalog.EnsureFolder("A");
        var ids = new long[count];

        using var transaction = catalog.Connection.BeginTransaction();
        using var cmd = catalog.Connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO photos(id, folder_id, file_name, rel_path, size, mtime_utc, content_hash, width, height,
                               orientation, user_rotation, rating, pick, color, missing, added_utc)
            VALUES($id, $folder, $name, $path, 100, 0, $hash, 10, 20, 1, 0, 0, 0, 0, 0, 0);
            INSERT INTO faces(id, photo_id, x, y, w, h, person_id, state, source, created_utc)
            VALUES($id, $id, 0.1, 0.1, 0.2, 0.2, NULL, 0, 1, 0);
            """;
        var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        var folder = cmd.Parameters.Add("$folder", SqliteType.Integer);
        var name = cmd.Parameters.Add("$name", SqliteType.Text);
        var path = cmd.Parameters.Add("$path", SqliteType.Text);
        var hash = cmd.Parameters.Add("$hash", SqliteType.Text);
        folder.Value = folderId;

        for (int index = 0; index < count; index++)
        {
            long value = 1_000_000 + index;
            string fileName = $"suelta-{value}.jpg";
            id.Value = value;
            name.Value = fileName;
            path.Value = $"A/{fileName}";
            hash.Value = "hash-" + value;
            cmd.ExecuteNonQuery();
            ids[index] = value;
        }

        transaction.Commit();
        return ids;
    }

    /// <summary>Cuenta las caras confirmadas de una persona.</summary>
    public static int ConfirmedFor(AppServices services, long personId) =>
        services.Session!.Db.Catalog.GetFaces(new FaceQuery(FaceState.Confirmed, PersonId: personId)).Count;

    private static string? FindEngineExecutable()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Argos.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            return null;
        }

        string path = Path.Combine(dir.FullName, EngineRelativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? path : null;
    }
}
