using System.IO;

namespace Argos.Core.Collections;

/// <summary>La carpeta raíz de la colección no existe.</summary>
public sealed class CollectionNotFoundException : DirectoryNotFoundException
{
    /// <summary>Crea la excepción con la ruta pedida.</summary>
    public CollectionNotFoundException(string rootPath)
        : base($"No se encuentra la carpeta de la colección '{rootPath}'. Comprueba que el disco está conectado.")
    {
    }
}

/// <summary>No se puede escribir en `_argos`.</summary>
public sealed class CollectionAccessException : IOException
{
    /// <summary>Crea la excepción con el directorio y la causa.</summary>
    public CollectionAccessException(string argosDir, Exception inner)
        : base($"No se pudo escribir en '{argosDir}'. Comprueba los permisos o abre la colección en solo lectura.", inner)
    {
    }
}
