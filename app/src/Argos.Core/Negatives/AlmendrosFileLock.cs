using System.Collections.Concurrent;
using System.IO;

namespace Argos.Core.Negatives;

/// <summary>
/// Cerrojo compartido por la carpeta de datos de Almendros. El puente de la página y la
/// sincronización con las carpetas lo usan para no escribir <c>almendros.json</c> a la vez.
/// </summary>
internal static class AlmendrosFileLock
{
    private static readonly ConcurrentDictionary<string, object> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Cerrojo de una carpeta; la misma carpeta devuelve siempre el mismo objeto.</summary>
    internal static object For(string directory)
    {
        string key = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Gates.GetOrAdd(key, _ => new object());
    }

    /// <summary>Ejecuta una acción con el cerrojo de la carpeta.</summary>
    internal static void Run(string directory, Action action)
    {
        lock (For(directory))
            action();
    }

    /// <summary>Evalúa una función con el cerrojo de la carpeta.</summary>
    internal static T Run<T>(string directory, Func<T> action)
    {
        lock (For(directory))
            return action();
    }
}
