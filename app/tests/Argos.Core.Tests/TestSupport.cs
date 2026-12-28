using System;
using System.IO;
using Argos.Core.Storage;

namespace Argos.Core.Tests.Storage;

/// <summary>Directorio temporal aislado por prueba.</summary>
internal sealed class TempDir : IDisposable
{
    public string Root { get; }

    public TempDir()
    {
        Root = Path.Combine(Path.GetTempPath(), "argos-almacen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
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

/// <summary>Datos de ejemplo para las pruebas de almacén.</summary>
internal static class Samples
{
    public static NewPhoto Photo(long folderId, string relPath) => new(
        folderId,
        Path.GetFileName(relPath),
        relPath,
        100,
        0,
        "hash-" + relPath,
        10,
        20,
        1,
        null);
}
