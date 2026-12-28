using System.Reflection;

namespace Argos.App.Shell;

/// <summary>Datos que presentan el programa en «Acerca de».</summary>
public static class ProgramInfo
{
    /// <summary>Dirección pública del código.</summary>
    public const string RepositoryUrl = "https://github.com/jaimealekos/argos";

    /// <summary>Versión del ensamblado, con tres cifras.</summary>
    public static string Version { get; } =
        typeof(ProgramInfo).Assembly.GetName().Version?.ToString(3)
        ?? throw new InvalidOperationException("El ensamblado de Argos no declara versión.");
}
