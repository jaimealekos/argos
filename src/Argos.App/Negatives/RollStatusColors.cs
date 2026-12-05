namespace Argos.App.Negatives;

/// <summary>
/// Único mapa de estados de carrete a color CSS. Los valores salen de las variables <c>--c-*</c>
/// de <c>Negatives/almendros/index.html</c> (tema oscuro, propuesta 23); el mismo color pinta la
/// página, la búsqueda, el árbol, la cabecera y el panel de información.
/// </summary>
public static class RollStatusColors
{
    private static readonly IReadOnlyDictionary<string, string> Colors =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Cargado"] = "#2fbfa8",
            ["Revelar"] = "#ff5b14",
            ["Revelando"] = "#9b6bf5",
            ["Revelado"] = "#2e8fff",
            ["Recogido"] = "#e8b62c",
            ["Escaneado"] = "#3fbf5f",
            ["Archivado"] = "#5a6169",
        };

    /// <summary>Color del estado, o null si está vacío o no se conoce.</summary>
    public static string? For(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return null;
        return Colors.TryGetValue(status.Trim(), out string? color) ? color : null;
    }
}
