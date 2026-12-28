using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Argos.Core.Collections;

/// <summary>Titular de un bloqueo de colección.</summary>
public sealed record LockInfo(string Machine, int ProcessId, DateTime StartedUtc, DateTime HeartbeatUtc);

/// <summary>Fichero `argos.lock` que garantiza un solo escritor por colección.</summary>
public sealed class CollectionLock : IDisposable
{
    /// <summary>Nombre del fichero de bloqueo dentro de `_argos`.</summary>
    internal const string FileName = "argos.lock";

    private const int BusyRetries = 5;
    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(20);

    private readonly string _path;
    private readonly LockInfo _info;
    private bool _disposed;

    private CollectionLock(string path, LockInfo info)
    {
        _path = path;
        _info = info;
    }

    /// <summary>
    /// Intenta tomar el bloqueo. Devuelve null si lo tiene otro proceso vivo, con
    /// <paramref name="holder"/> apuntando al titular; un bloqueo caducado se toma.
    /// </summary>
    public static CollectionLock? TryAcquire(string argosDir, TimeSpan staleAfter, out LockInfo? holder)
    {
        if (argosDir is null)
            throw new ArgumentNullException(nameof(argosDir));

        holder = null;
        Directory.CreateDirectory(argosDir);
        string path = Path.Combine(argosDir, FileName);

        if (!TryOpenExclusive(path, out FileStream? stream))
        {
            holder = TryRead(path);
            Log("el bloqueo está ocupado por otro proceso");
            return null;
        }

        using (stream!)
        {
            LockInfo? current = Read(stream!);
            if (current is not null && IsHeldByOther(current, staleAfter))
            {
                holder = current;
                return null;
            }

            var mine = new LockInfo(Environment.MachineName, Environment.ProcessId, DateTime.UtcNow, DateTime.UtcNow);
            Write(stream!, mine);
            return new CollectionLock(path, mine);
        }
    }

    /// <summary>
    /// Verdadero si otro proceso o equipo mantiene el bloqueo vivo. No toma el bloqueo: solo lo lee;
    /// si el fichero está abierto en exclusiva por otro, se considera ocupado. Este mismo proceso
    /// no cuenta como «otro».
    /// </summary>
    public static bool IsHeldByAnother(string argosDir, TimeSpan staleAfter)
    {
        if (argosDir is null)
            throw new ArgumentNullException(nameof(argosDir));

        string path = Path.Combine(argosDir, FileName);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            LockInfo? current = Read(stream);
            if (current is null)
                return false;
            if (string.Equals(current.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase) &&
                current.ProcessId == Environment.ProcessId)
                return false;
            return IsHeldByOther(current, staleAfter);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            // No se puede leer: otro proceso lo tiene abierto en exclusiva.
            return File.Exists(path);
        }
        catch (UnauthorizedAccessException)
        {
            return File.Exists(path);
        }
    }

    /// <summary>Actualiza la hora del latido para que otros equipos no lo consideren caducado.</summary>
    public void Heartbeat()
    {
        if (_disposed)
            return;

        try
        {
            using var stream = OpenExclusive(_path);
            LockInfo? current = Read(stream);
            if (current is null || !IsMine(current))
                return;

            Write(stream, current with { HeartbeatUtc = DateTime.UtcNow });
        }
        catch (IOException ex)
        {
            Log("no se pudo actualizar el latido", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log("no hay permiso para actualizar el latido", ex);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            if (!File.Exists(_path))
                return;

            LockInfo? current = TryRead(_path);
            if (current is null || IsMine(current))
                File.Delete(_path);
            else
                Log($"el bloqueo pasó a {current.Machine}/{current.ProcessId}; no se borra");
        }
        catch (IOException ex)
        {
            Log("no se pudo soltar el bloqueo", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log("no hay permiso para soltar el bloqueo", ex);
        }
    }

    private bool IsMine(LockInfo info) =>
        info.ProcessId == _info.ProcessId
        && string.Equals(info.Machine, _info.Machine, StringComparison.OrdinalIgnoreCase);

    private static bool TryOpenExclusive(string path, out FileStream? stream)
    {
        for (int attempt = 0; attempt <= BusyRetries; attempt++)
        {
            try
            {
                stream = OpenExclusive(path);
                return true;
            }
            catch (IOException) when (attempt < BusyRetries)
            {
                Thread.Sleep(BusyRetryDelay);
            }
            catch (IOException)
            {
                stream = null;
                return false;
            }
        }

        stream = null;
        return false;
    }

    private static FileStream OpenExclusive(string path) =>
        new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static LockInfo? TryRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Read(stream);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static LockInfo? Read(FileStream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        try
        {
            return JsonSerializer.Deserialize<LockInfo>(stream);
        }
        catch (JsonException)
        {
            // Fichero de bloqueo ilegible: se trata como caducado.
            return null;
        }
    }

    private static void Write(FileStream stream, LockInfo info)
    {
        stream.Seek(0, SeekOrigin.Begin);
        stream.SetLength(0);
        JsonSerializer.Serialize(stream, info);
        stream.Flush(flushToDisk: true);
    }

    private static bool IsHeldByOther(LockInfo info, TimeSpan staleAfter)
    {
        if (string.Equals(info.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            return IsProcessAlive(info.ProcessId);

        return DateTime.UtcNow - info.HeartbeatUtc < staleAfter;
    }

    private static bool IsProcessAlive(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void Log(string message, Exception? error = null) =>
        Trace.TraceWarning(error is null ? $"argos.lock: {message}" : $"argos.lock: {message}: {error.Message}");
}
