namespace Argos.App.Browser;

/// <summary>Un chip de filtro activo: clave estable, texto visible e icono opcional.</summary>
public sealed record FilterChip(string Key, string Text, string? IconGlyph);

/// <summary>
/// Una sugerencia de la caja de búsqueda. <see cref="Kind"/>: person, folder, place, year,
/// content, text, roll, film o camera; <see cref="Value"/> lleva el identificador o el texto a
/// aplicar. <see cref="StatusColor"/> y <see cref="Snippet"/> solo los usan los carretes.
/// </summary>
public sealed record SearchSuggestion(
    string Kind, string Text, string? Secondary, object Value,
    string? StatusColor = null, string? Snippet = null);
