using Argos.Core.Storage;

namespace Argos.App.Browser;

/// <summary>
/// Bloqueo común para todo el acceso a la base de datos de la pantalla Principal. La conexión de
/// SQLite de la colección no es segura entre hilos, así que cualquier lectura o escritura del
/// navegador (rejilla, árbol, barra de filtros y panel) se serializa aquí y se ejecuta fuera del
/// hilo de interfaz con <c>Task.Run</c>. Es el mismo objeto que <see cref="CatalogGate.Lock"/>, con el
/// que el escaneo y el análisis de Core se serializan frente al navegador.
/// </summary>
internal static class BrowserDatabase
{
    /// <summary>Cerrojo que serializa el acceso a la base de datos desde el navegador.</summary>
    public static readonly object Lock = CatalogGate.Lock;
}
