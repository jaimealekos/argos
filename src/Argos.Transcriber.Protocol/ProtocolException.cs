namespace Argos.Transcriber.Protocol;

/// <summary>Una línea del protocolo no es válida o la operación es desconocida.</summary>
public sealed class ProtocolException : Exception
{
    /// <summary>Crea el error con el motivo y la línea recibida.</summary>
    public ProtocolException(string message, string line)
        : base($"{message} Línea: {Abbreviate(line)}")
    {
    }

    private static string Abbreviate(string line) =>
        line.Length <= 200 ? line : line[..200] + "…";
}
