namespace Argos.App.Shell;

/// <summary>Pantallas principales de Argos: Inicio y las cuatro pestañas de una colección.</summary>
public enum Screen
{
    /// <summary>Inicio, sin colección abierta.</summary>
    Home,

    /// <summary>Pestaña Carpetas (rejilla de miniaturas).</summary>
    Browser,

    /// <summary>Pestaña Personas.</summary>
    People,

    /// <summary>Pestaña Línea temporal.</summary>
    Timeline,

    /// <summary>Pestaña Caras, solo con «Modo organizar».</summary>
    Faces,

    /// <summary>Pestaña Mapa: dónde se hizo cada foto.</summary>
    Map,

    /// <summary>Pestaña Negativos (Almendros), solo en colecciones de negativos.</summary>
    Negatives,

    /// <summary>Pantalla Notas de audio: la lista de grabaciones y su reproductor.</summary>
    AudioNotes,
}
