namespace Argos.Core.Search;

/// <summary>Umbrales y banco de conceptos de la búsqueda por contenido, con valores por defecto documentados.</summary>
public sealed record ContentSearchOptions
{
    /// <summary>
    /// Banco de conceptos genéricos en castellano. La puntuación de cada foto se corrige
    /// restándole su similitud media con estas palabras («hubness»): una foto que se parece
    /// vagamente a todo deja de colarse en cualquier consulta.
    /// </summary>
    public static IReadOnlyList<string> DefaultConceptBank { get; } = Array.AsReadOnly(new[]
    {
        "persona", "gente", "interior", "exterior", "objeto", "comida", "animal", "coche",
        "edificio", "calle", "texto", "documento", "pantalla", "paisaje", "cielo", "agua",
        "árbol", "planta", "mueble", "cama", "ropa", "cara", "mano", "niño", "bebé",
        "noche", "día", "ciudad", "campo", "casa", "habitación", "cocina", "baño", "libro",
        "papel", "foto", "dibujo", "arte", "luz", "sombra", "color", "blanco", "negro",
        "suelo", "pared", "ventana", "puerta", "mesa", "silla", "juguete", "tienda", "cartel",
    });

    /// <summary>Palabras del banco de conceptos; por defecto, las 52 documentadas arriba.</summary>
    public IReadOnlyList<string> ConceptBank { get; init; } = DefaultConceptBank;

    /// <summary>Número máximo de resultados devueltos (el corte por z ya limita la lista).</summary>
    public int MaxResults { get; init; } = 2000;

    /// <summary>Puntuación típica mínima: se descartan las filas con z inferior a este valor.</summary>
    public double MinZScore { get; init; } = 1.7;
}

/// <summary>Foto encontrada y su similitud corregida con la consulta.</summary>
public sealed record ContentHit(long PhotoId, float Score);
