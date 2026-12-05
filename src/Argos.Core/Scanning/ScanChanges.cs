namespace Argos.Core.Scanning;

/// <summary>
/// Novedades que un escaneo encontraría en disco, sin aplicarlas al catálogo: fotos nuevas,
/// cambiadas, movidas, desaparecidas y ficheros ilegibles.
/// </summary>
public sealed record ScanChanges(int Added, int Updated, int Moved, int Missing, int Failed)
{
    /// <summary>Hay alguna novedad que un escaneo tendría que escribir en el catálogo.</summary>
    public bool HasChanges => Added + Updated + Moved + Missing > 0;
}
