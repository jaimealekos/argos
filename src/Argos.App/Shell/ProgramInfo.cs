using System.Reflection;

namespace Argos.App.Shell;

/// <summary>
/// Datos que presentan el programa. La sinopsis y el desarrollo son el original de los del README;
/// «Acerca de» no los enseña.
/// </summary>
public static class ProgramInfo
{
    /// <summary>Qué es el programa, en una línea.</summary>
    public const string SINOPSIS_PROGRAMA =
        "Organiza fotos familiares y negativos, reconoce caras y guarda sus relatos";

    /// <summary>Qué hace en concreto.</summary>
    public const string DESARROLLO_PROGRAMA =
        "Recorre las carpetas de una colección y la ordena por carpetas, fechas, personas y lugares. "
        + "Busca por lo que sale en la foto, lleva el registro de los carretes y graba y transcribe lo que "
        + "se cuenta de cada imagen. Los datos se escriben en la propia foto y todo se procesa en el equipo.";

    /// <summary>Dirección pública del código.</summary>
    public const string RepositoryUrl = "https://github.com/jaimealekos/argos";

    /// <summary>Versión del ensamblado, con tres cifras.</summary>
    public static string Version { get; } =
        typeof(ProgramInfo).Assembly.GetName().Version?.ToString(3)
        ?? throw new InvalidOperationException("El ensamblado de Argos no declara versión.");
}
