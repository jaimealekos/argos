using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Argos.Core.Tests.Imaging;

namespace Argos.Core.Tests.Scanning;

/// <summary>Colección temporal con sesión abierta y utilidades para escribir ficheros.</summary>
internal sealed class ScanTempDir : IDisposable
{
    public string Root { get; }

    public CollectionSession Session { get; }

    private ScanTempDir(string root, CollectionSession session)
    {
        Root = root;
        Session = session;
    }

    public static ScanTempDir Create()
    {
        string root = Path.Combine(Path.GetTempPath(), "argos-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new ScanTempDir(root, CollectionSession.Open(root));
    }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public void WriteJpeg(string rel, int width = 40, int height = 30, int orientation = 1, string? taken = null)
    {
        string full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        Synthetic.WriteJpeg(full, width, height, orientation, taken);
    }

    public void WriteBytes(string rel, byte[] bytes)
    {
        string full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    public void Dispose()
    {
        Session.Dispose();

        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún bloqueado no debe hacer fallar la prueba.
        }
        catch (UnauthorizedAccessException)
        {
            // Una ACL restaurada a medias no debe hacer fallar la prueba.
        }
    }
}

/// <summary>Niega el acceso de lectura a un directorio y lo restaura al liberarse.</summary>
internal sealed class DeniedDirectory : IDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly DirectorySecurity _original;

    private DeniedDirectory(DirectoryInfo directory, DirectorySecurity original)
    {
        _directory = directory;
        _original = original;
    }

    public static DeniedDirectory DenyRead(string path)
    {
        var directory = new DirectoryInfo(path);
        DirectorySecurity original = directory.GetAccessControl();
        IdentityReference user = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("No pude obtener el usuario actual para denegar el acceso.");

        DirectorySecurity modified = directory.GetAccessControl();
        modified.AddAccessRule(new FileSystemAccessRule(user,
            FileSystemRights.ListDirectory | FileSystemRights.ReadData, AccessControlType.Deny));
        directory.SetAccessControl(modified);

        return new DeniedDirectory(directory, original);
    }

    public void Dispose() => _directory.SetAccessControl(_original);
}

/// <summary>Recoge el progreso de un escaneo en memoria, sin depender del subproceso.</summary>
internal sealed class RecordingProgress : IProgress<ScanProgress>
{
    private readonly List<ScanProgress> _items = new();

    public IReadOnlyList<ScanProgress> Items
    {
        get
        {
            lock (_items)
                return _items.ToArray();
        }
    }

    public void Report(ScanProgress value)
    {
        lock (_items)
            _items.Add(value);
    }
}

/// <summary>Ejecuta una acción síncrona con cada informe de progreso (p. ej. cancelar a mitad).</summary>
internal sealed class ActionProgress : IProgress<ScanProgress>
{
    private readonly Action<ScanProgress> _action;

    public ActionProgress(Action<ScanProgress> action) => _action = action;

    public void Report(ScanProgress value) => _action(value);
}

/// <summary>Acumula los ids y los lotes notificados por `PhotosChanged`.</summary>
internal sealed class ChangeCollector
{
    private readonly List<long> _ids = new();

    public IReadOnlyList<long> Ids
    {
        get
        {
            lock (_ids)
                return _ids.ToArray();
        }
    }

    public List<int> Batches { get; } = new();

    public void OnChanged(object? sender, IReadOnlyCollection<long> ids)
    {
        lock (_ids)
        {
            _ids.AddRange(ids);
            Batches.Add(ids.Count);
        }
    }
}
