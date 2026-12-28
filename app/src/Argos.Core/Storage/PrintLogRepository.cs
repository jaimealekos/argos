using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Argos.Core.Collections;
using Argos.Core.Printing;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Storage;

/// <summary>
/// Registro de impresión de una colección: solo añade filas a `print_log` y las lee. Si la colección
/// está en solo lectura se abre una sesión temporal escribible; si tampoco se puede, la fila queda
/// en un fichero pendiente local y se vuelca en la siguiente escritura posible.
/// </summary>
public static class PrintLogRepository
{
    /// <summary>Ruta del fichero de filas pendientes de este equipo.</summary>
    public static string PendingPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "printlog-pending.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly object PendingGate = new();

    private const string Columns =
        "when_utc, photo_id, rel_path, sheet_name, sheet_width_cm, sheet_height_cm, paper_size, paper_type, " +
        "quality, dpi, pixel_width, pixel_height, enlargement, copies, borderless, printer, profile";

    /// <summary>
    /// Anota un trabajo. Nunca lanza por falta de escritura: en ese caso lo deja pendiente en
    /// <paramref name="pendingPath"/>. Devuelve true si la fila quedó ya en la colección.
    /// </summary>
    public static bool Append(CollectionSession session, PrintLogEntry entry, string? pendingPath = null)
    {
        if (session is null)
            throw new ArgumentNullException(nameof(session));
        if (entry is null)
            throw new ArgumentNullException(nameof(entry));

        if (!session.ReadOnly)
        {
            Insert(session, entry);
            DrainPending(session, pendingPath);
            return true;
        }

        CollectionSession? writable = TryOpenWritable(session.RootPath);
        if (writable is not null)
        {
            using (writable)
            {
                Insert(writable, entry);
                DrainPending(writable, pendingPath);
            }
            return true;
        }

        AddPending(session.RootPath, entry, pendingPath);
        return false;
    }

    /// <summary>Filas de la colección, de más reciente a más antigua.</summary>
    public static IReadOnlyList<PrintLogEntry> List(CollectionSession session)
    {
        if (session is null)
            throw new ArgumentNullException(nameof(session));

        lock (CatalogGate.Lock)
        {
            return Read(session.Db.Catalog.Connection);
        }
    }

    /// <summary>
    /// Suma los registros de todas las colecciones indicadas más las filas pendientes. Las
    /// colecciones que no se pueden leer (disco desconectado o base sin la tabla) se devuelven en
    /// <see cref="PrintLogAllResult.UnavailableCollections"/> y no interrumpen la lectura del resto.
    /// </summary>
    public static PrintLogAllResult ListAll(IEnumerable<(string Root, string Name)> collections,
        string? pendingPath = null)
    {
        if (collections is null)
            throw new ArgumentNullException(nameof(collections));

        var rows = new List<PrintLogRow>();
        var unavailable = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach ((string root, string name) in collections)
        {
            string normalized = Normalize(root);
            known.Add(normalized);
            IReadOnlyList<PrintLogEntry>? entries = TryReadCollection(normalized);
            if (entries is null)
            {
                unavailable.Add(name);
                continue;
            }

            foreach (PrintLogEntry entry in entries)
                rows.Add(new PrintLogRow(name, normalized, entry));
        }

        foreach (PendingEntry pending in LoadPending(pendingPath))
        {
            string normalized = Normalize(pending.CollectionRoot);
            string name = known.Contains(normalized)
                ? collections.First(c => Normalize(c.Root).Equals(normalized, StringComparison.OrdinalIgnoreCase)).Name
                : Path.GetFileName(normalized);
            rows.Add(new PrintLogRow(name, normalized, pending.Entry));
        }

        return new PrintLogAllResult(
            rows.OrderByDescending(row => row.Entry.When).ThenByDescending(row => row.Entry.PhotoId).ToArray(),
            unavailable);
    }

    /// <summary>Pasa al registro de la colección las filas pendientes que se puedan escribir.</summary>
    public static void DrainPending(CollectionSession session, string? pendingPath = null)
    {
        if (session is null || session.ReadOnly)
            return;

        List<PendingEntry> pending = LoadPending(pendingPath);
        if (pending.Count == 0)
            return;

        string root = Normalize(session.RootPath);
        var pendingNow = new List<PendingEntry>();
        foreach (PendingEntry item in pending)
        {
            if (!Normalize(item.CollectionRoot).Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                pendingNow.Add(item);
                continue;
            }

            try
            {
                Insert(session, item.Entry);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning(
                    $"No puedo pasar una impresión pendiente al registro de «{root}»: {ex.Message}");
                pendingNow.Add(item);
            }
        }

        SavePending(pendingNow, pendingPath);
    }

    /// <summary>Filas pendientes de este equipo (para la vista general).</summary>
    public static IReadOnlyList<(string CollectionRoot, PrintLogEntry Entry)> ListPending(string? pendingPath = null)
        => LoadPending(pendingPath).Select(item => (item.CollectionRoot, item.Entry)).ToArray();

    private static CollectionSession? TryOpenWritable(string rootPath)
    {
        try
        {
            CollectionSession session = CollectionSession.Open(rootPath);
            if (!session.ReadOnly)
                return session;

            session.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static IReadOnlyList<PrintLogEntry>? TryReadCollection(string root)
    {
        if (!Directory.Exists(root))
            return null;

        try
        {
            using CatalogDb db = CatalogDb.Open(Path.Combine(root, "_argos"),
                DriveKind.IsNetwork(root) ? JournalMode.Delete : JournalMode.Wal, readOnly: true);
            lock (CatalogGate.Lock)
            {
                return Read(db.Catalog.Connection);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static void Insert(CollectionSession session, PrintLogEntry entry)
    {
        lock (CatalogGate.Lock)
        {
            using SqliteCommand cmd = session.Db.Catalog.Connection.CreateCommand();
            cmd.CommandText =
                $"INSERT INTO print_log({Columns}) VALUES(" +
                "$when, $photo, $rel, $sheet, $width, $height, $paperSize, $paperType, $quality, " +
                "$dpi, $pixelWidth, $pixelHeight, $enlargement, $copies, $borderless, $printer, $profile);";
            cmd.Parameters.AddWithValue("$when", ToUtc(entry.When));
            cmd.Parameters.AddWithValue("$photo", (object?)entry.PhotoId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$rel", (object?)entry.PhotoRelPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sheet", entry.SheetName);
            cmd.Parameters.AddWithValue("$width", entry.SheetWidthCm);
            cmd.Parameters.AddWithValue("$height", entry.SheetHeightCm);
            cmd.Parameters.AddWithValue("$paperSize", (object?)entry.PaperSize ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$paperType", (object?)entry.PaperType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$quality", (object?)entry.Quality ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dpi", entry.Dpi);
            cmd.Parameters.AddWithValue("$pixelWidth", entry.PixelWidth);
            cmd.Parameters.AddWithValue("$pixelHeight", entry.PixelHeight);
            cmd.Parameters.AddWithValue("$enlargement", entry.Enlargement);
            cmd.Parameters.AddWithValue("$copies", entry.Copies);
            cmd.Parameters.AddWithValue("$borderless", entry.Borderless ? 1 : 0);
            cmd.Parameters.AddWithValue("$printer", entry.Printer);
            cmd.Parameters.AddWithValue("$profile", (object?)entry.Profile ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    private static IReadOnlyList<PrintLogEntry> Read(SqliteConnection connection)
    {
        var list = new List<PrintLogEntry>();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText =
            $"SELECT {Columns} FROM print_log ORDER BY when_utc DESC, id DESC;";
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new PrintLogEntry(
                FromUtc(reader.GetInt64(0)),
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetDouble(4),
                reader.GetDouble(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt32(11),
                reader.GetDouble(12),
                reader.GetInt32(13),
                reader.GetInt32(14) != 0,
                reader.GetString(15),
                reader.IsDBNull(16) ? null : reader.GetString(16)));
        }

        return list;
    }

    private static long ToUtc(DateTime when)
        => new DateTimeOffset(DateTime.SpecifyKind(when, DateTimeKind.Local)).ToUnixTimeSeconds();

    private static DateTime FromUtc(long seconds)
        => DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;

    private static void AddPending(string root, PrintLogEntry entry, string? pendingPath)
    {
        lock (PendingGate)
        {
            List<PendingEntry> pending = LoadPending(pendingPath);
            pending.Add(new PendingEntry(Normalize(root), entry));
            SavePending(pending, pendingPath);
        }
    }

    private static List<PendingEntry> LoadPending(string? pendingPath)
    {
        string path = pendingPath ?? PendingPath;
        if (!File.Exists(path))
            return [];

        try
        {
            List<PendingEntry>? pending = JsonSerializer.Deserialize<List<PendingEntry>>(
                File.ReadAllText(path), JsonOptions);
            return pending ?? [];
        }
        catch (JsonException ex)
        {
            string quarantined = QuarantinePending(path);
            Trace.TraceWarning(
                $"El fichero de impresiones pendientes «{path}» no se puede leer ({ex.Message}); " +
                $"se guarda como «{quarantined}» y se empieza uno nuevo.");
            return [];
        }
    }

    private static string QuarantinePending(string path)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string target = $"{path}.corrupt-{stamp}";
        for (int copy = 2; File.Exists(target); copy++)
            target = $"{path}.corrupt-{stamp}-{copy}";

        File.Move(path, target);
        return target;
    }

    private static void SavePending(List<PendingEntry> pending, string? pendingPath)
    {
        string path = pendingPath ?? PendingPath;
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(pending, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static string Normalize(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private sealed record PendingEntry(string CollectionRoot, PrintLogEntry Entry);
}
