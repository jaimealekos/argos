using System;
using System.Collections.Generic;
using System.IO;

namespace Argos.Core.Model;

/// <summary>Utilidades para rutas relativas a la raíz de la colección.</summary>
public static class RelPath
{
    /// <summary>
    /// Normaliza una ruta relativa: convierte '\' en '/', quita barras de los
    /// extremos, colapsa las repetidas y rechaza '..' y rutas absolutas.
    /// </summary>
    public static string Normalize(string relative)
    {
        if (relative is null)
            throw new ArgumentNullException(nameof(relative));

        string path = relative.Replace('\\', '/').Trim();
        if (IsAbsolute(path))
            throw InvalidPath(relative);

        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (part == "..")
                throw InvalidPath(relative);
            if (part == ".")
                continue;
            kept.Add(part);
        }

        return string.Join('/', kept);
    }

    /// <summary>Convierte una ruta absoluta en relativa a <paramref name="root"/>, sin distinguir mayúsculas.</summary>
    public static string FromAbsolute(string root, string absolute)
    {
        if (root is null)
            throw new ArgumentNullException(nameof(root));
        if (absolute is null)
            throw new ArgumentNullException(nameof(absolute));

        string normalizedRoot = root.Replace('\\', '/').TrimEnd('/');
        string normalizedAbsolute = absolute.Replace('\\', '/');

        if (string.Equals(normalizedRoot, normalizedAbsolute, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        if (!normalizedAbsolute.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"La ruta '{absolute}' no está dentro de la raíz '{root}'.");

        return Normalize(normalizedAbsolute.Substring(normalizedRoot.Length + 1));
    }

    /// <summary>Combina la raíz con una ruta relativa normalizada, usando los separadores de Windows.</summary>
    public static string ToAbsolute(string root, string relative)
    {
        string normalized = Normalize(relative);
        return Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Carpeta contenedora; cadena vacía si la ruta es la raíz.</summary>
    public static string Parent(string relative)
    {
        string normalized = Normalize(relative);
        int slash = normalized.LastIndexOf('/');
        return slash < 0 ? string.Empty : normalized.Substring(0, slash);
    }

    /// <summary>Último segmento de la ruta.</summary>
    public static string FileName(string relative)
    {
        string normalized = Normalize(relative);
        int slash = normalized.LastIndexOf('/');
        return slash < 0 ? normalized : normalized.Substring(slash + 1);
    }

    private static bool IsAbsolute(string path) =>
        path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';

    private static ArgumentException InvalidPath(string relative) =>
        new($"La ruta relativa '{relative}' no es válida: no puede salir de la colección ni ser absoluta.");
}
