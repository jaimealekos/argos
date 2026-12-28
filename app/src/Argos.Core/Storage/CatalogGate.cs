namespace Argos.Core.Storage;

/// <summary>
/// Cerrojo común de la conexión del catálogo. La conexión de SQLite de una colección no es segura
/// entre hilos: el navegador, el escaneo, el análisis y la importación, que la usan desde hilos
/// distintos, serializan aquí cada acceso. Quien lo tome debe soltarlo pronto: la lectura de
/// ficheros y las llamadas al motor van fuera.
/// </summary>
public static class CatalogGate
{
    /// <summary>Objeto de bloqueo; reentrante en el mismo hilo, como todo <c>lock</c>.</summary>
    public static readonly object Lock = new();
}
