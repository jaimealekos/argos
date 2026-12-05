namespace Argos.Core.Storage;

/// <summary>Se intentó escribir en una colección abierta en solo lectura.</summary>
public sealed class ReadOnlyCatalogException : InvalidOperationException
{
    /// <summary>Crea la excepción con el motivo por el que la colección es de solo lectura.</summary>
    public ReadOnlyCatalogException(string reason)
        : base($"La colección está abierta en solo lectura ({reason}). Ciérrala en el otro equipo para editar.")
    {
    }
}

/// <summary>Ya existe una persona con ese nombre.</summary>
public sealed class DuplicateNameException : InvalidOperationException
{
    /// <summary>Nombre duplicado.</summary>
    public string PersonName { get; }

    /// <summary>Crea la excepción con el nombre que chocó.</summary>
    public DuplicateNameException(string personName)
        : base($"Ya existe una persona con el nombre «{personName}».")
    {
        PersonName = personName;
    }
}

/// <summary>La base de datos se creó con una versión de esquema más nueva.</summary>
public sealed class SchemaTooNewException : InvalidOperationException
{
    /// <summary>Versión de esquema encontrada en la base.</summary>
    public int SchemaVersion { get; }

    /// <summary>Crea la excepción con la versión encontrada.</summary>
    public SchemaTooNewException(int schemaVersion)
        : base($"Esta colección se creó con una versión más nueva de Argos (esquema {schemaVersion}). Actualiza Argos.")
    {
        SchemaVersion = schemaVersion;
    }
}
